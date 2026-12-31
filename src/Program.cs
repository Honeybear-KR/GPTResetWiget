using System;
using System.Net;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Codex Reset Widget")]
[assembly: AssemblyDescription("Tibo(@thsottiaux) Codex reset countdown desktop widget")]
[assembly: AssemblyProduct("GPTResetWidget")]
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: AssemblyFileVersion("1.5.0.0")]

namespace GPTResetWidget
{
    internal static class Program
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "Local\\GPTResetWidget_SingleInstance", out createdNew);
            if (!createdNew)
            {
                Application.EnableVisualStyles();
                MessageBox.Show(
                    "Codex Reset Widget이 이미 실행 중입니다.\n시스템 트레이 아이콘에서 위젯을 확인하거나 우클릭해 표시할 수 있습니다.",
                    "Codex Reset Widget",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                _singleInstanceMutex.Dispose();
                return;
            }

            try
            {
                // 최신 HTTPS(TLS 1.2) 활성화
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                AppConfig config = ConfigStore.Load();
                Application.Run(new WidgetForm(config));
            }
            finally
            {
                if (_singleInstanceMutex != null)
                {
                    _singleInstanceMutex.ReleaseMutex();
                    _singleInstanceMutex.Dispose();
                }
            }
        }
    }
}
