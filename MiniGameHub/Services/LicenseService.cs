using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MiniGameHub.Services;

public static class LicenseService
{
    private static readonly byte[] EncodedSecret =
    {
        0x1A, 0x2F, 0x3C, 0x4D, 0x5E, 0x6F, 0x70, 0x81,
        0x19, 0x28, 0x37, 0x46, 0x55, 0x64, 0x73, 0x82
    };
    private const byte SecretMask = 0x5A;

    private static readonly string LicensePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MiniGameHub",
        "license.dat");

    private static byte[] GetHmacKey()
    {
        var raw = new byte[EncodedSecret.Length];
        for (int i = 0; i < EncodedSecret.Length; i++)
            raw[i] = (byte)(EncodedSecret[i] ^ SecretMask);
        return raw;
    }

    public static string GetHwid()
    {
        string machineGuid = "";
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            machineGuid = key?.GetValue("MachineGuid")?.ToString() ?? "";
        }
        catch { }

        string mac = "";
        try
        {
            mac = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet &&
                            !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                            !n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase) &&
                            !n.Description.Contains("Radmin", StringComparison.OrdinalIgnoreCase) &&
                            !n.Description.Contains("TAP", StringComparison.OrdinalIgnoreCase) &&
                            !n.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase))
                .Select(n => n.GetPhysicalAddress().ToString())
                .FirstOrDefault(m => !string.IsNullOrEmpty(m)) ?? "";
        }
        catch { }

        string raw = $"{Environment.MachineName}|{Environment.ProcessorCount}|{Environment.OSVersion.VersionString}|{machineGuid}|{mac}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16];
    }

    public static bool ValidateKeyFormat(string key, string hwid, out string type, out string error)
    {
        type = "";
        error = "";
        if (string.IsNullOrWhiteSpace(key))
        {
            error = "Vui lòng nhập key.";
            return false;
        }

        var parts = key.Trim().ToUpperInvariant().Split('-');
        if (parts.Length != 4 || parts[0] != "MGH")
        {
            error = "Định dạng key không hợp lệ (MGH-TYPE-NONCE-SIG).";
            return false;
        }

        type = parts[1];
        string nonce = parts[2];
        string sig = parts[3];

        if (type != "PERM" && type != "1M")
        {
            error = "Loại key không hợp lệ (chỉ hỗ trợ PERM hoặc 1M).";
            return false;
        }

        string payload = $"{type}|{nonce}";
        using var hmac = new HMACSHA256(GetHmacKey());
        byte[] expected = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        string expectedSig = Convert.ToHexString(expected)[..8];

        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(sig),
                Encoding.ASCII.GetBytes(expectedSig)))
        {
            error = "Key không khớp với thiết bị này hoặc đã bị chỉnh sửa.";
            return false;
        }

        return true;
    }

    public static bool ActivateKey(string key, out string message)
    {
        string hwid = GetHwid();
        if (!ValidateKeyFormat(key, hwid, out string type, out string error))
        {
            message = error;
            return false;
        }

        var existing = LoadLocalData();
        if (existing != null && existing.UsedKeys != null && existing.UsedKeys.Contains(key.Trim().ToUpperInvariant()))
        {
            message = "Key này đã được sử dụng trước đó. Vui lòng nhập key mới.";
            return false;
        }

        if (!VerifyWithServer(key.Trim().ToUpperInvariant(), hwid, out string serverErr))
        {
            message = serverErr;
            return false;
        }

        var used = existing?.UsedKeys ?? new System.Collections.Generic.List<string>();
        used.Add(key.Trim().ToUpperInvariant());

        var data = new LicenseData
        {
            Hwid = hwid,
            Key = key.Trim().ToUpperInvariant(),
            Type = type,
            ActivatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = type == "PERM" ? DateTime.MaxValue : DateTime.UtcNow.AddDays(30),
            UsedKeys = used
        };

        SaveLocalData(data);
        message = type == "PERM"
            ? "Kích hoạt bản Vĩnh viễn thành công!"
            : $"Kích hoạt bản 1 Tháng thành công! Hết hạn: {data.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy}";
        return true;
    }

    public static bool IsLicensed(out string statusMessage)
    {
        string hwid = GetHwid();
        var data = LoadLocalData();
        if (data == null || data.Hwid != hwid)
        {
            statusMessage = "Chưa kích hoạt bản quyền trên thiết bị này.";
            return false;
        }

        if (!ValidateKeyFormat(data.Key, hwid, out _, out string err))
        {
            statusMessage = err;
            return false;
        }

        if (data.Type != "PERM" && DateTime.UtcNow > data.ExpiresAtUtc)
        {
            statusMessage = "Key 1 tháng đã hết hạn. Vui lòng nhập key mới.";
            return false;
        }

        statusMessage = data.Type == "PERM" ? "Bản quyền: Vĩnh viễn" : $"Hạn dùng đến: {data.ExpiresAtUtc.ToLocalTime():dd/MM/yyyy}";
        return true;
    }

    private static bool VerifyWithServer(string key, string hwid, out string error)
    {
        error = "";
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var payload = JsonSerializer.Serialize(new { action = "verify_and_bind", key, hwid });
            var content = new StringContent(payload, Encoding.UTF8, "application/json");
            var resp = client.PostAsync("https://script.google.com/macros/s/AKfycbwpKOSj7_Jvs657vxRwrnE6HYr2fcWL0oOCI8qsDofHhOe2d2RSthgTw5gIaBND15cnTw/exec", content).GetAwaiter().GetResult();
            string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("ok", out var okProp) && okProp.GetBoolean())
                return true;
            error = doc.RootElement.TryGetProperty("error", out var errProp) ? errProp.GetString() ?? "Key bị từ chối." : "Key bị từ chối.";
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static void SaveLocalData(LicenseData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LicensePath)!);
        string json = JsonSerializer.Serialize(data);
        byte[] plain = Encoding.UTF8.GetBytes(json);
        byte[] encrypted = ProtectedData.Protect(plain, Encoding.UTF8.GetBytes(GetHwid()), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(LicensePath, encrypted);
    }

    private static LicenseData? LoadLocalData()
    {
        try
        {
            if (!File.Exists(LicensePath)) return null;
            byte[] encrypted = File.ReadAllBytes(LicensePath);
            byte[] plain = ProtectedData.Unprotect(encrypted, Encoding.UTF8.GetBytes(GetHwid()), DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<LicenseData>(Encoding.UTF8.GetString(plain));
        }
        catch
        {
            return null;
        }
    }

    private sealed class LicenseData
    {
        public string Hwid { get; set; } = "";
        public string Key { get; set; } = "";
        public string Type { get; set; } = "";
        public DateTime ActivatedAtUtc { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public System.Collections.Generic.List<string> UsedKeys { get; set; } = new();
    }
}
