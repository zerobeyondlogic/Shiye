using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Shiye;

internal sealed record CollectionLabel(string Id, string Name);
internal sealed record SavedCollection(string Id, string Name, string[] ItemIds);
internal sealed record CollectionRequest(string? Name, bool Reuse = false);
internal sealed record MembershipChange(string[]? ItemIds, string[]? Add = null, string[]? Remove = null);
internal sealed record LibrarySnapshot(long Revision, List<JsonElement> Items, SavedCollection[] Collections);

internal sealed partial class Library
{
    // Project membership is independent of archive paths, tags and generated references.
    public LibrarySnapshot Snapshot()
    {
        lock (gate) return new(Revision, Cards(), Collections());
    }

    public SavedCollection[] Collections()
    {
        lock (gate)
        {
            // Hide trashed entries without removing membership, including the last item in a folder.
            using var cmd=Command("""
                SELECT c.id, c.name, group_concat(e.id)
                FROM collections c
                LEFT JOIN collection_items m ON m.collection_id=c.id
                LEFT JOIN entries e ON e.id=m.item_id AND json_extract(e.card,'$.trashed') IS NULL
                GROUP BY c.rowid ORDER BY c.rowid DESC
                """);
            using var reader=cmd.ExecuteReader();
            var result=new List<SavedCollection>();
            while(reader.Read())
                result.Add(new(reader.GetString(0),reader.GetString(1),reader.IsDBNull(2)?[]:reader.GetString(2).Split(',')));
            return result.ToArray();
        }
    }

    CollectionLabel[] CollectionsForItem(string itemId)
    {
        using var cmd=Command("""
            SELECT c.id,c.name FROM collections c JOIN collection_items m ON c.id=m.collection_id
            WHERE m.item_id=$p0 ORDER BY c.rowid DESC
            """,itemId);
        using var reader=cmd.ExecuteReader();
        var result=new List<CollectionLabel>();
        while(reader.Read()) result.Add(new(reader.GetString(0),reader.GetString(1)));
        return result.ToArray();
    }

    static string CollectionName(string? value)
    {
        string name=Text.Line(value,66);
        if(name.Length==0)throw new InputException("请填写收藏夹名称。");
        if(name.Length>64)throw new InputException("收藏夹名称不能超过 64 个字符。");
        return name;
    }

    CollectionLabel? CollectionByName(string name)
    {
        using var cmd=Command("SELECT id,name FROM collections WHERE name_key=$p0",Text.Fold(name));
        using var reader=cmd.ExecuteReader();
        return reader.Read()?new(reader.GetString(0),reader.GetString(1)):null;
    }

    public CollectionLabel CreateCollection(string? value,bool reuse=false)
    {
        string name=CollectionName(value);
        lock(gate)
        {
            if(CollectionByName(name) is {} prior)
            {
                if(!reuse)throw new InputException("同名收藏夹已存在。");
                return prior;
            }
            var id=Guid.NewGuid().ToString("N")[..12];
            using var cmd=Command("INSERT INTO collections(id,name,name_key) VALUES($p0,$p1,$p2)",id,name,Text.Fold(name));
            cmd.ExecuteNonQuery();
            Interlocked.Increment(ref revision);
            return new(id,name);
        }
    }

    public CollectionLabel RenameCollection(string id,string? value)
    {
        string name=CollectionName(value);
        lock(gate)
        {
            if(CollectionByName(name) is {} other && other.Id!=id)throw new InputException("同名收藏夹已存在。");
            using var cmd=Command("UPDATE collections SET name=$p1,name_key=$p2 WHERE id=$p0",id,name,Text.Fold(name));
            if(cmd.ExecuteNonQuery()!=1)throw new InputException("找不到这个收藏夹。");
            Interlocked.Increment(ref revision);
            return new(id,name);
        }
    }

    public void DeleteCollection(string id)
    {
        lock(gate)
        {
            // ON DELETE CASCADE affects only collection_items. Never touch entries or their files.
            using var cmd=Command("DELETE FROM collections WHERE id=$p0",id);
            if(cmd.ExecuteNonQuery()!=1)throw new InputException("找不到这个收藏夹。");
            Interlocked.Increment(ref revision);
        }
    }

    string[] CheckedCollections(string[]? values)
    {
        if(values is not {Length:>0})return [];
        var ids=values.Distinct().ToArray();
        using var cmd=Command("SELECT count(*) FROM collections WHERE id IN (SELECT value FROM json_each($p0))",Json.Encode(ids));
        if((long)cmd.ExecuteScalar()! != ids.Length)throw new InputException("收藏夹已不存在，请重新选择。");
        return ids;
    }

    int AddMembers(string[] itemIds,string[] collectionIds,SqliteTransaction tx)
    {
        using var cmd=Command("""
            INSERT OR IGNORE INTO collection_items(collection_id,item_id)
            SELECT c.value,e.value FROM json_each($p0) c CROSS JOIN json_each($p1) e
            """,Json.Encode(collectionIds),Json.Encode(itemIds));
        cmd.Transaction=tx;
        return cmd.ExecuteNonQuery();
    }

    public int ChangeMembership(MembershipChange patch)
    {
        lock(gate)
        {
            var ids=patch.ItemIds?.Distinct().ToArray()??[];
            if(ids.Length==0)throw new InputException("请选择收藏。");
            var add=CheckedCollections(patch.Add);
            var remove=CheckedCollections(patch.Remove);
            if(add.Intersect(remove).Any())throw new InputException("不能同时加入和移出同一个收藏夹。");
            using var check=Command("""
                SELECT count(*) FROM entries WHERE id IN (SELECT value FROM json_each($p0))
                AND json_extract(card,'$.trashed') IS NULL
                """,Json.Encode(ids));
            if((long)check.ExecuteScalar()! != ids.Length)throw new InputException("部分收藏已移入回收站或不存在，请重新选择。");

            // Apply only explicit changes so that another window's assignments are retained.
            using var tx=db.BeginTransaction();
            int changed=add.Length==0 ? 0 : AddMembers(ids,add,tx);
            if(remove.Length>0)
            {
                using var cmd=Command("""
                    DELETE FROM collection_items WHERE collection_id IN (SELECT value FROM json_each($p0))
                    AND item_id IN (SELECT value FROM json_each($p1))
                    """,Json.Encode(remove),Json.Encode(ids));
                cmd.Transaction=tx;
                changed+=cmd.ExecuteNonQuery();
            }
            tx.Commit();
            if(changed>0)Interlocked.Increment(ref revision);
            return changed;
        }
    }
}
