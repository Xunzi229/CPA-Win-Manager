using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CpaManager
{
    public static class SettingsStore
    {
        public static readonly byte[] Magic = Encoding.ASCII.GetBytes("CPA-SETTINGS\0\x01");
        public const string SettingsFilename = "manager-settings.json";
        public const string LegacySettingsFilename = "manager-settings.dat";

        public static void WriteSettings(string path, string payload)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir ?? ".", ".manager-settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temp, payload, new UTF8Encoding(false));
                FileSafety.AtomicReplace(temp, path, 4);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        public static Dictionary<string, object> ReadSettings(string path, bool migrate, string legacyPath, Action<string> onReset)
        {
            string source = path;
            if (!File.Exists(path) && !string.IsNullOrEmpty(legacyPath) && File.Exists(legacyPath))
            {
                source = legacyPath;
            }
            if (!File.Exists(source))
            {
                return new Dictionary<string, object>(StringComparer.Ordinal);
            }
            byte[] data = File.ReadAllBytes(source);
            bool hasMagic = HasMagic(data);
            Dictionary<string, object> value;
            if (hasMagic)
            {
                try
                {
                    byte[] encrypted = new byte[data.Length - Magic.Length];
                    Array.Copy(data, Magic.Length, encrypted, 0, encrypted.Length);
                    byte[] plain = DpapiHelper.Unprotect(encrypted);
                    value = ParseDictBytes(plain);
                }
                catch (Exception)
                {
                    if (migrate)
                    {
                        string backup = source + ".bak-" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                        FileSafety.AtomicReplace(source, backup, 2);
                        if (onReset != null) onReset(backup);
                    }
                    return new Dictionary<string, object>(StringComparer.Ordinal);
                }
            }
            else
            {
                value = ParseDictBytes(data);
            }
            if (migrate && (source != path || hasMagic))
            {
                WriteSettings(path, JsonUtil.Stringify(value, true));
                if (source != path && File.Exists(source))
                {
                    File.Delete(source);
                }
            }
            return value;
        }

        private static bool HasMagic(byte[] data)
        {
            if (data == null || data.Length < Magic.Length) return false;
            for (int i = 0; i < Magic.Length; i++)
            {
                if (data[i] != Magic[i]) return false;
            }
            return true;
        }

        private static Dictionary<string, object> ParseDictBytes(byte[] bytes)
        {
            try
            {
                string text = Encoding.UTF8.GetString(bytes);
                return JsonUtil.ParseDict(text);
            }
            catch (Exception ex)
            {
                throw new IOException("配置文件损坏，原文件未修改。", ex);
            }
        }
    }
}
