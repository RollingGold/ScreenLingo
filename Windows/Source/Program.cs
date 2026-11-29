using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]
[assembly: AssemblyInformationalVersion("v0.1.0-alpha1")]

namespace ScreenLingo
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.SecurityProtocol = SecurityProtocolType.SystemDefault;

            if (args.Length == 2 && args[0] == "--self-test")
                return Verification.Run(args[1]);
            if (args.Length == 2 && args[0] == "--test-connection")
            {
                try
                {
                    using (var http = NewHttpClient())
                    {
                        var result = new Translator(http, null).TestConnectionAsync(CancellationToken.None).GetAwaiter().GetResult();
                        File.WriteAllLines(args[1], result);
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    File.WriteAllText(args[1], ex.GetBaseException().Message);
                    return 1;
                }
            }

            using (var form = new MainForm())
                Application.Run(form);
            return 0;
        }

        internal static HttpClient NewHttpClient()
        {
            return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(5)
            };
        }
    }
}
