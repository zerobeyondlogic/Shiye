using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Microsoft.Win32;

namespace Shiye;

internal sealed record PaperPalette(Color Page, Color Paper, Color Ink, Color Soft, Color Mute, Color Line,
    Color Bar, Color Accent, bool Night)
{
    static Color Hex(string hex) => ColorTranslator.FromHtml("#"+hex);
    public static readonly PaperPalette Day = new(Hex("f2f0e9"), Hex("faf9f4"), Hex("2d302a"), Hex("474b42"),
        Hex("676c62"), Hex("d5d5c9"), Hex("a8afa1"), Hex("55654f"), false);
    public static readonly PaperPalette Dark = new(Hex("1b1d1a"), Hex("242722"), Hex("e2e0d6"), Hex("cacbc0"),
        Hex("a1a599"), Hex("3c4038"), Hex("666e60"), Hex("abb99c"), true);
    public static PaperPalette Resolve(string? setting)
    {
        if (setting == "dark") return Dark;
        if (setting == "light") return Day;
        var appTheme=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme",1);
        return appTheme is 0 ? Dark : Day;
    }
    public Color Wash => Color.FromArgb((Paper.R*8 + Accent.R*2)/10,(Paper.G*8 + Accent.G*2)/10,(Paper.B*8 + Accent.B*2)/10);
}

internal enum MenuSymbol { Book, Clipboard, Add, Folder, Power, Bell, Exit, Separator }

/// <summary>Custom illustration and text rendering, retaining menu semantics, focus, DPI scaling and keyboard navigation.</summary>
internal sealed class PaperMenu : ContextMenuStrip
{
    readonly Func<PaperPalette> current;
    PaperPalette palette;
    readonly List<PaperRow> rows = [];
    public PaperMenu(Func<PaperPalette> paletteProvider)
    {
        current=paletteProvider;
        palette=current();
        ShowCheckMargin=false;
        ShowImageMargin=false;
        ShowItemToolTips=false;
        Renderer=new PaperRenderer(this);
        BackColor=palette.Paper;
        Font=new Font("Microsoft YaHei UI",10f,FontStyle.Regular,GraphicsUnit.Point);
        Padding=new Padding(ScaleUnit(6));
        AutoClose=true;
        TabStop=false;
        AccessibleName="拾页菜单";
    }

    public ToolStripMenuItem AddAction(string label,MenuSymbol symbol,Action action,Func<bool>? state=null)
    {
        var row=new PaperRow(this,label,symbol,state);
        row.Click+=(_,_)=>action();
        rows.Add(row);
        Items.Add(row);
        return row;
    }
    public void Rule()
    {
        var line=new PaperRow(this,"",MenuSymbol.Separator,null);
        rows.Add(line);
        Items.Add(line);
    }

    int ScaleUnit(int px) => (int)Math.Round(px*Math.Max(96,DeviceDpi)/96f);

    public override Size GetPreferredSize(Size constrainingSize)
    {
        if (rows is not { Count: >0 }) return base.GetPreferredSize(constrainingSize);
        return new Size(ScaleUnit(232), rows.Sum(r=>r.Height)+2*ScaleUnit(6));
    }

    public void RefreshPalette()
    {
        palette=current();
        BackColor=palette.Paper;
        Padding=new Padding(ScaleUnit(6));
        foreach(var item in rows)
        {
            item.RefreshState();
            item.Margin=new Padding(ScaleUnit(6),item==rows[0]?Math.Max(0,ScaleUnit(6)-2):0,0,0);
            item.Size=item.GetPreferredSize(Size.Empty);
        }
        AutoSize=false;
        Size=GetPreferredSize(Size.Empty);
        PerformLayout();
        RefreshShape();
        Invalidate(true);
    }
    protected override void OnOpening(System.ComponentModel.CancelEventArgs e)
    {
        RefreshPalette();
        base.OnOpening(e);
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        RefreshShape();
    }
    void RefreshShape()
    {
        if(Width<24||Height<24||!IsHandleCreated)return;
        using var outline=Rounded(new RectangleF(0,0,Width,Height),ScaleUnit(11));
        Region=new Region(outline);
    }

    static GraphicsPath Rounded(RectangleF area,float radius)
    {
        var path=new GraphicsPath();
        float d=Math.Min(radius*2,Math.Min(area.Width,area.Height));
        path.AddArc(area.X,area.Y,d,d,180,90);
        path.AddArc(area.Right-d,area.Y,d,d,270,90);
        path.AddArc(area.Right-d,area.Bottom-d,d,d,0,90);
        path.AddArc(area.X,area.Bottom-d,d,d,90,90);
        path.CloseFigure();
        return path;
    }
    sealed class PaperRenderer(PaperMenu menu):ToolStripRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(menu.palette.Paper);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            float w=Math.Max(1,menu.DeviceDpi/96f);
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using var line=new Pen(menu.palette.Line,w);
            using var edge=Rounded(new(w*.5f,w*.5f,menu.Width-w,menu.Height-w),menu.ScaleUnit(11));
            e.Graphics.DrawPath(line,edge);
        }
    }

    sealed class PaperRow:ToolStripMenuItem
    {
        readonly PaperMenu parent;
        readonly MenuSymbol symbol;
        readonly Func<bool>? getState;
        public PaperRow(PaperMenu menu,string text,MenuSymbol icon,Func<bool>? state)
        {
            parent=menu; symbol=icon; getState=state;
            Text=text;
            AutoSize=false;
            Padding=Padding.Empty;
            Margin=Padding.Empty;
            Size=GetPreferredSize(Size.Empty);
            AccessibleName=text;
            if(symbol==MenuSymbol.Separator)
            {
                Enabled=false;
                AccessibleRole=AccessibleRole.Separator;
            }
            else AccessibleRole=AccessibleRole.MenuItem;
        }
        public override Size GetPreferredSize(Size constrainingSize)
        {
            if(parent==null)return base.GetPreferredSize(constrainingSize);
            return new Size(parent.ScaleUnit(220),parent.ScaleUnit(symbol switch
            {
                MenuSymbol.Separator=>11,MenuSymbol.Book=>48,_=>44
            }));
        }
        public void RefreshState()
        {
            if(getState!=null)Checked=getState();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p=parent.palette;
            var g=e.Graphics;
            float scale=parent.DeviceDpi/96f;
            int U(float units)=>(int)Math.Round(units*scale);
            int mid=Height/2;
            using var paper=new SolidBrush(p.Paper);
            g.FillRectangle(paper,0,0,Width,Height);
            if(symbol==MenuSymbol.Separator)
            {
                using var rule=new Pen(p.Line,1);
                g.DrawLine(rule,U(12),mid,Width-U(12),mid);
                return;
            }
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            bool active=Enabled&&(Selected||Pressed);
            if(active)
            {
                using var background=Rounded(new RectangleF(0,U(1),Width,Height-U(2)),U(6));
                using var hover=new SolidBrush(p.Wash);
                g.FillPath(hover,background);
            }
            var title=symbol==MenuSymbol.Book;
            var text=!Enabled?p.Mute:title?p.Accent:p.Ink;
            var stroke=title?p.Accent:!Enabled?p.Bar:active?p.Accent:p.Soft;
            DrawIcon(g,stroke,U(12),mid-U(10),scale);
            int trailing=U(getState!=null?57:32);
            var rect=new Rectangle(U(44),0,Width-U(44)-trailing,Height);
            using var font=new Font(title?"Noto Serif SC":"Microsoft YaHei UI",U(title?16:14),title?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
            g.TextRenderingHint=TextRenderingHint.ClearTypeGridFit;
            TextRenderer.DrawText(g,Text,font,rect,text,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|
                TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
            if(getState!=null)
            {
                var track=new RectangleF(Width-U(45),mid-U(9),U(32),U(18));
                using var pill=Rounded(track,U(9));
                using var color=new SolidBrush(Checked&&Enabled?p.Accent:p.Bar);
                g.FillPath(color,pill);
                using var handle=new SolidBrush(p.Paper);
                var d=track.Height-U(5);
                float x=Checked?track.Right-d-U(2.5f):track.Left+U(2.5f);
                g.FillEllipse(handle,x,mid-d*.5f,d,d);
            }
            else if(title)
            {
                using var pen=new Pen(p.Accent,1.4f*scale){StartCap=LineCap.Round,EndCap=LineCap.Round};
                var x=Width-U(25);
                g.DrawLine(pen,x-U(4),mid+U(4),x+U(4),mid-U(4));
                g.DrawLines(pen,new Point[]{new(x-U(3),mid-U(4)),new(x+U(4),mid-U(4)),new(x+U(4),mid+U(3))});
            }
        }

        void DrawIcon(Graphics g,Color color,int left,int top,float scale)
        {
            var saved=g.Save();
            g.TranslateTransform(left,top);
            g.ScaleTransform(scale,scale);
            using var pen=new Pen(color,1.45f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
            void Line(params PointF[] pts)=>g.DrawLines(pen,pts);
            void Box(float x,float y,float w,float h,float r)
            {
                using var path=Rounded(new(x,y,w,h),r);
                g.DrawPath(pen,path);
            }
            switch(symbol)
            {
                case MenuSymbol.Book:
                    using(var mark=new SolidBrush(color))
                    {
                        g.FillPolygon(mark,new PointF[]{new(4,1.5f),new(16,1.5f),new(16,18.5f),new(10,14.5f),new(4,18.5f)});
                        using var cut=new Pen(Selected?parent.palette.Wash:parent.palette.Paper,1.3f);
                        g.DrawLine(cut,7,6,13,6);g.DrawLine(cut,7,9,11,9);
                    }
                    break;
                case MenuSymbol.Clipboard:
                    Box(7,1.7f,6,4,1.4f);
                    Line(new(6.7f,3.6f),new(3.4f,3.6f),new(3.4f,17.8f),new(16.6f,17.8f),new(16.6f,3.6f),new(13.3f,3.6f));
                    Line(new(7,9.5f),new(13,9.5f));Line(new(7,13),new(11,13));
                    break;
                case MenuSymbol.Add:
                    Box(2.3f,2.3f,15.4f,15.4f,3);
                    Line(new(6,10),new(14,10));Line(new(10,6),new(10,14));
                    break;
                case MenuSymbol.Folder:
                    Line(new(2,7.4f),new(2,4),new(8,4),new(10,6),new(18,6),new(18,16.5f),new(2,16.5f),new(2,7.4f));
                    Line(new(2,8.5f),new(18,8.5f));
                    break;
                case MenuSymbol.Power:
                    g.DrawArc(pen,2.7f,3.3f,14.6f,14.6f,-55,290);
                    Line(new(10,1.8f),new(10,9.7f));
                    break;
                case MenuSymbol.Bell:
                    g.DrawBezier(pen,3,14.4f,6,12.4f,2,3.4f,10,3.4f);
                    g.DrawBezier(pen,10,3.4f,18,3.4f,14,12.4f,17,14.4f);
                    Line(new(3,14.4f),new(17,14.4f));Line(new(10,1.8f),new(10,3));
                    g.DrawArc(pen,8.1f,14.2f,3.8f,4,12,156);
                    break;
                case MenuSymbol.Exit:
                    Line(new(9,2.9f),new(3,2.9f),new(3,17.1f),new(9,17.1f));
                    Line(new(8,10),new(18,10));Line(new(14,6),new(18,10),new(14,14));
                    break;
            }
            g.Restore(saved);
        }
    }
}
