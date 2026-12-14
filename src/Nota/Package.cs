using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

namespace Nota
{
    internal static class Package
    {
        private const string Releases = "https://github.com/Dakirchik/Nota/releases/latest";

        internal static async Task CheckAsync()
        {
            try
            {
                string json;
                using (var client = new WebClient())
                {
                    client.Headers[HttpRequestHeader.UserAgent] = "DAKIR-Nota";
                    var request = client.DownloadStringTaskAsync(new Uri("https://api.github.com/repos/Dakirchik/Nota/releases/latest"));
                    if (await Task.WhenAny(request, Task.Delay(12000)) != request)
                    {
                        client.CancelAsync();
                        throw new TimeoutException();
                    }
                    json = await request;
                }
                var match = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9]+\\.[0-9]+\\.[0-9]+)\"");
                Version latest;
                if (!Version.TryParse(match.Groups[1].Value, out latest)) throw new FormatException();
                var current = typeof(Package).Assembly.GetName().Version;
                if (latest <= current)
                    MessageBox.Show("Установлена актуальная версия " + current.ToString(3), "Нота");
                else if (MessageBox.Show("Доступна Нота " + latest + ". Открыть страницу загрузки?", "Нота",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(Releases) { UseShellExecute = true });
            }
            catch (Exception)
            {
                MessageBox.Show("Не удалось проверить GitHub. Проверьте интернет или повторите позже.", "Нота");
            }
        }

        internal static bool Remove()
        {
            string path = typeof(Package).Assembly.Location;
            if (MessageBox.Show("Отключить автозапуск, закрыть Ноту и отправить этот файл в корзину?\n\n" +
                path + "\n\nНастройки и Яндекс Музыка останутся.", "Удалить Ноту?",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return false;
            try
            {
                if (Startup.IsEnabled() && !Startup.SetEnabled(false))
                    throw new IOException("Не удалось отключить автозапуск.");
                // Wait for this exact instance to release its image. Never delete a replacement.
                const string cleanup = @"
$ErrorActionPreference='Stop'
try {
    $file = $env:NOTA_REMOVE_FILE
    $p = Get-Process -Id ([int]$env:NOTA_REMOVE_PID) -ErrorAction SilentlyContinue
    if ($p -and !$p.WaitForExit(15000)) { throw 'busy' }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $env:NOTA_REMOVE_HASH) { throw 'changed' }
    Add-Type -AssemblyName Microsoft.VisualBasic
    [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($file,'OnlyErrorDialogs','SendToRecycleBin')
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][System.Windows.Forms.MessageBox]::Show('Не удалось удалить Ноту. Закройте её и удалите файл вручную.','Нота')
}";
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,
                    @"WindowsPowerShell\v1.0\powershell.exe"), "-NoProfile -NonInteractive -Command \"" + cleanup + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                info.EnvironmentVariables["NOTA_REMOVE_FILE"] = path;
                info.EnvironmentVariables["NOTA_REMOVE_PID"] = Process.GetCurrentProcess().Id.ToString();
                using (var stream = File.OpenRead(path))
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    info.EnvironmentVariables["NOTA_REMOVE_HASH"] = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                Process.Start(info);
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show("Не удалось начать удаление. " + e.Message, "Нота");
                return false;
            }
        }
    }
}
