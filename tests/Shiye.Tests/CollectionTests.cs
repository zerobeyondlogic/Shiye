using System.Text.Json;
using Xunit;

namespace Shiye.Tests;

public sealed class CollectionTests : IDisposable
{
    readonly StorePaths paths=new(Path.Combine(Path.GetTempPath(),"ShiyeTests",Guid.NewGuid().ToString("N")));
    public void Dispose()
    {
        if(Directory.Exists(paths.Root)&&Path.GetDirectoryName(paths.Root)==Path.Combine(Path.GetTempPath(),"ShiyeTests"))
            Directory.Delete(paths.Root,true);
    }

    [Fact]
    public void NamesAreUniqueAndSurviveRestartIncludingEmptyCollections()
    {
        string originalId;
        using(var db=new Library(paths))
        {
            var first=db.CreateCollection("  Project   A ");
            originalId=first.Id;
            Assert.Equal("Project A",first.Name);
            Assert.Equal(first,db.CreateCollection("project a",true));
            Assert.Throws<InputException>(()=>db.CreateCollection("ＰＲＯＪＥＣＴ A"));
            Assert.Throws<InputException>(()=>db.CreateCollection(" \n "));
            Assert.Throws<InputException>(()=>db.CreateCollection(new string('文',65)));
            var empty=db.CreateCollection("另一个");
            Assert.Throws<InputException>(()=>db.RenameCollection(first.Id,empty.Name));
            db.RenameCollection(first.Id,"传感器 / 线路图");
            Assert.Throws<InputException>(()=>db.RenameCollection("missing","其他"));
            Assert.Equal(2,db.Snapshot().Collections.Length);
        }
        using var restored=new Library(paths);
        var project=restored.Collections().Single(c=>c.Id==originalId);
        Assert.Empty(project.ItemIds);
        Assert.Equal("传感器 / 线路图",project.Name);
        Assert.Empty(restored.Cards());
        Assert.Single(Directory.GetDirectories(paths.Root)); // Only .拾页; project names are not paths.
    }

    [Fact]
    public void ExistingAndNewLinksJoinMultipleCollectionsWithoutNewTasks()
    {
        using var db=new Library(paths);
        var a=db.CreateCollection("项目一");
        var b=db.CreateCollection("项目二");
        const string url="https://example.org/paper";
        var existing=db.Add(new(Content:url,CollectionIds:[a.Id]))[0];
        db.Change(existing.Id,e=>{e.Status=Stage.Ready;e.Title="保留标题";e.Note="我的备注";e.Report="原报告";e.Analyzed=DateTimeOffset.Now;},true,true);
        var before=db.Get(existing.Id);
        string file=Path.Combine(paths.Folder(before.Folder),"分析报告.md");
        File.WriteAllText(file,"本地修改过的文件");
        var batch=db.Add(new(Content:url+"?utm_source=news\nhttps://example.org/home",CollectionIds:[a.Id,b.Id,b.Id]));
        Assert.Equal(2,batch.Length);
        Assert.True(batch[0].Duplicate);
        Assert.False(batch[0].Enriched);
        Assert.Equal(existing.Id,batch[0].Id);
        Assert.Equal(batch[1].Id,Assert.Single(db.Pending()));
        Assert.All(db.Collections(),c=>Assert.Equal(2,c.ItemIds.Length));
        Assert.Equal(0,db.ChangeMembership(new([existing.Id],[a.Id,b.Id])));
        Assert.Equal(2,db.Detail(existing.Id).Collections!.Length);
        Assert.Equal(1,db.ChangeMembership(new([existing.Id],Remove:[a.Id])));
        Assert.Equal(b.Id,Assert.Single(db.Detail(existing.Id).Collections!).Id);
        db.DeleteCollection(b.Id);
        Assert.Empty(db.Detail(existing.Id).Collections!);
        Assert.Equal(2,db.Cards().Count);
        Assert.Equal(Json.Encode(before),Json.Encode(db.Get(existing.Id)));
        Assert.Equal("本地修改过的文件",File.ReadAllText(file));
        Assert.Equal(0,db.Usage("all").Totals.Calls);
        Assert.DoesNotContain("项目一",AnalysisEngine.Prompt(db.Detail(batch[1].Id),""));
    }

    [Fact]
    public void InvalidAssignmentNeverWritesPartialMembershipOrQueuesItems()
    {
        using var db=new Library(paths);
        var folder=db.CreateCollection("新项目");
        Assert.Throws<InputException>(()=>db.Add(new(Content:"资料",CollectionIds:[folder.Id,"missing"])));
        Assert.Empty(db.Cards());
        var ids=db.Add(new(Content:"https://example.org/a\nhttps://example.org/b")).Select(i=>i.Id).ToArray();
        Assert.Throws<InputException>(()=>db.ChangeMembership(new([..ids,"missing"],[folder.Id])));
        Assert.Throws<InputException>(()=>db.ChangeMembership(new(ids,[folder.Id],[folder.Id])));
        Assert.Empty(Assert.Single(db.Collections()).ItemIds);
        var start=db.Revision;
        Assert.Equal(2,db.ChangeMembership(new(ids,[folder.Id])));
        Assert.True(db.Revision>start);
        Assert.Equal(2,db.ChangeMembership(new(ids,Remove:[folder.Id])));
        Assert.Empty(db.Detail(ids[0]).Collections!);
        db.DeleteCollection(folder.Id);
        Assert.Throws<InputException>(()=>db.ChangeMembership(new(ids,[folder.Id])));
        Assert.Throws<InputException>(()=>db.DeleteCollection(folder.Id));
    }

    [Fact]
    public void TrashHidesAndRestoreRetainsMembershipEvenAcrossReanalysis()
    {
        string id,first,second;
        using(var db=new Library(paths))
        {
            first=db.CreateCollection("装配图").Id;
            second=db.CreateCollection("参考文档").Id;
            id=db.Add(new(Content:"一份资料",CollectionIds:[first,second]))[0].Id;
            db.Change(id,e=>e.Trashed=DateTimeOffset.Now,true);
            Assert.All(db.Collections(),c=>Assert.Empty(c.ItemIds));
            Assert.Empty(db.Detail(id).Collections!);
            Assert.Throws<InputException>(()=>db.ChangeMembership(new([id],[first])));
            db.DeleteCollection(first);
            db.RenameCollection(second,"终稿");
        }
        using var restarted=new Library(paths);
        var recovered=restarted.Add(new(Content:"一份资料"))[0];
        Assert.True(recovered.Restored);
        Assert.Equal(id,recovered.Id);
        restarted.Change(id,e=>{e.Title="报告新标题";e.Status=Stage.Ready;},true,true);
        Assert.Equal(new CollectionLabel(second,"终稿"),Assert.Single(restarted.Detail(id).Collections!));
        Assert.Equal(id,Assert.Single(Assert.Single(restarted.Snapshot().Collections).ItemIds));
    }

    [Fact]
    public void BookmarkAndJsonExportsIncludeOnlyVisibleAssignments()
    {
        using var db=new Library(paths);
        var a=db.CreateCollection("外壳 <修订> & 结构");
        var b=db.CreateCollection("设计参考");
        db.CreateCollection("空文件夹");
        db.Add(new(Content:"https://example.org/shared",CollectionIds:[a.Id,b.Id]));
        db.Add(new(Content:"https://example.org/unassigned"));
        var removed=db.Add(new(Content:"https://example.org/hidden",CollectionIds:[b.Id]))[0];
        db.Change(removed.Id,e=>e.Trashed=DateTimeOffset.Now);
        var output=new Desktop(db,new Startup(false)).Export();
        string html=File.ReadAllText(Directory.GetFiles(output,"*.html").Single());
        Assert.Contains("<H3>外壳 &lt;修订&gt; &amp; 结构</H3>",html);
        Assert.Contains("<H3>空文件夹</H3>",html);
        Assert.DoesNotContain("hidden",html);
        Assert.Contains("https://example.org/unassigned",html);
        Assert.Equal(2,html.Split("https://example.org/shared").Length-1);
        var json=Json.Decode<JsonElement[]>(File.ReadAllText(Directory.GetFiles(output,"*.json").Single()));
        Assert.Equal(2,json.Length);
        Assert.Equal(2,json.Single(r=>r.GetProperty("url").GetString()!.EndsWith("/shared")).GetProperty("collections").GetArrayLength());
    }
}
