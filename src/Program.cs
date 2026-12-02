using System;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("空间信号可视化")]
[assembly: AssemblyDescription("同步显示二维热力图、三维曲面图和电压波形")]
[assembly: AssemblyProduct("空间信号可视化")]
[assembly: AssemblyVersion("1.14.0.0")]
[assembly: AssemblyFileVersion("1.14.0.0")]

namespace SpaceSignal
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Dashboard(Recording.LoadGridExample()));
        }
    }
}
