using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using Xunit;

namespace Shiye.Tests;
public class MenuTests
{
    [Fact]
    public void ShapesAndTogglesFollowActualState()
    {
        Exception? fail=null;
        var thread=new Thread(()=>{
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                bool startup=true,alerts=true,dark=false;
                using var m=new PaperMenu(()=>dark?PaperPalette.Dark:PaperPalette.Day);
                m.AddAction("打开拾页",MenuSymbol.Book,()=>{});
                m.Rule();
                m.AddAction("收藏剪贴板内容",MenuSymbol.Clipboard,()=>{});
                m.AddAction("添加收藏…",MenuSymbol.Add,()=>{});
                m.AddAction("打开收藏目录",MenuSymbol.Folder,()=>{});
                m.Rule();
                var a=m.AddAction("开机自启动",MenuSymbol.Power,()=>startup=!startup,()=>startup);
                var b=m.AddAction("完成通知",MenuSymbol.Bell,()=>alerts=!alerts,()=>alerts);
                m.Rule();
                m.AddAction("退出拾页",MenuSymbol.Exit,()=>{});
                m.CreateControl();
                _=m.Handle;
                m.RefreshPalette();
                Assert.True(a.Checked&&b.Checked);
                Assert.Equal(7,m.Items.Cast<ToolStripMenuItem>().Count(x=>x.Enabled));
                void Save(string name)
                {
                    m.RefreshPalette();
                    m.Size=m.GetPreferredSize(Size.Empty);
                    m.PerformLayout();
                    foreach(ToolStripMenuItem item in m.Items)
                    {
                        if(item.Enabled)
                        {
                            Assert.True(item.Width>170 && item.Height>=40,$"{item.Text} {item.Bounds}");
                            Assert.True(item.Bounds.Right<=m.Width && item.Bounds.Bottom<=m.Height,$"{item.Text} is clipped");
                        }
                    }
                    string? folder=Environment.GetEnvironmentVariable("SHIYE_MENU_PREVIEW");
                    if(folder==null)return;
                    Directory.CreateDirectory(folder);
                    using var bitmap=new Bitmap(m.Width,m.Height);
                    m.DrawToBitmap(bitmap,new Rectangle(0,0,m.Width,m.Height));
                    bitmap.Save(Path.Combine(folder,name+".png"),ImageFormat.Png);
                    File.WriteAllText(Path.Combine(folder,name+".txt"),
                        $"DPI = {m.DeviceDpi}   Size = {m.Size}\n"+
                        string.Join("\n",m.Items.Cast<ToolStripItem>().Select(i=>$"{i.Text} {i.Bounds}")));
                }
                Save("menu-day");
                dark=true;
                Save("menu-night");
                b.PerformClick();
                m.RefreshPalette();
                Assert.True(a.Checked);
                Assert.False(b.Checked);
                Save("menu-night-off");
            }
            catch(Exception ex){fail=ex;}
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if(fail!=null)throw fail;
    }
}
