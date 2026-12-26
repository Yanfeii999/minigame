using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace MiniGameHub.Services;

public static class UpdateService
{
    public const string CurrentVersion = "2.0.0";
    private const string DriveFolderUrl = "https://drive.google.com/drive/folders/1PJn9jSDO_Cvr7iuOcqboGkBORPcMOSh7";

    public static async Task<(bool hasUpdate, string latestVersion, string? downloadUrl)> CheckForUpdateAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

            string html = await http.GetStringAsync(DriveFolderUrl);

            // Match Google Drive file entries like ["<fileId>",...,"MiniGameHub_v2.0.1.exe"]
            var matches = System.Text.RegularExpressions.Regex.Matches(
                html,
                @"\[\[""([a-zA-Z0-9_-]{20,})""[^\]]*?""([^""]*?\.exe)""",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            string? bestUrl = null;
            Version? bestVer = Version.TryParse(CurrentVersion, out var cv) ? cv : new Version(2, 0, 0);

            foreach (System.Text.RegularExpressions.Match m in matches)
            {
                string fileId = m.Groups[1].Value;
                string fileName = m.Groups[2].Value;
                var verMatch = System.Text.RegularExpressions.Regex.Match(fileName, @"v?(\d+\.\d+\.\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (verMatch.Success && Version.TryParse(verMatch.Groups[1].Value, out var v) && v > bestVer)
                {
                    bestVer = v;
                    bestUrl = $"https://drive.google.com/uc?export=download&confirm=t&id={fileId}";
                }
            }

            if (bestUrl != null)
                return (true, bestVer.ToString(), bestUrl);

            return (false, "", null);
        }
        catch
        {
            return (false, "", null);
        }
    }

    public static async Task CheckAndPromptUpdateAsync()
    {
        var (hasUpdate, latestVersion, downloadUrl) = await CheckForUpdateAsync();
        if (!hasUpdate || string.IsNullOrEmpty(downloadUrl)) return;

        var result = Application.Current.Dispatcher.Invoke(() =>
            MessageBox.Show(
                $"Đã có phiên bản mới (v{latestVersion})!\nBạn có muốn tải và tự động cập nhật ngay không?",
                "Cập nhật Mini Game Hub",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information));

        if (result == MessageBoxResult.Yes)
            await DownloadAndApplyUpdateAsync(downloadUrl);
    }

    public static async Task<bool> DownloadAndApplyUpdateAsync(string downloadUrl)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("MiniGameHub/2.0");
            await DownloadAndApplyUpdateAsync(http, downloadUrl);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task DownloadAndApplyUpdateAsync(HttpClient http, string downloadUrl)
    {
        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(currentExe)) return;

        string tempExe = Path.Combine(Path.GetTempPath(), "MiniGameHub_update.exe");
        string batPath = Path.Combine(Path.GetTempPath(), "update_minigamehub.bat");

        using (var stream = await http.GetStreamAsync(downloadUrl))
        using (var fs = new FileStream(tempExe, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await stream.CopyToAsync(fs);
        }

        string batContent = $"""
            @echo off
            timeout /t 2 /nobreak > nul
            copy /y "{tempExe}" "{currentExe}" > nul
            del "{tempExe}" > nul 2>&1
            start "" "{currentExe}"
            del "%~f0" > nul 2>&1
            """;
        await File.WriteAllTextAsync(batPath, batContent);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"{batPath}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });

        Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());
    }
}
