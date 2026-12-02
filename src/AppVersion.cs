using System;
using System.Reflection;

namespace CpaManager
{
    public static class AppVersion
    {
        public const string SourceVersion = "1.5.22";

        public static string CurrentVersion()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                object[] attrs = asm.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                if (attrs != null && attrs.Length > 0)
                {
                    AssemblyInformationalVersionAttribute info = attrs[0] as AssemblyInformationalVersionAttribute;
                    if (info != null && !string.IsNullOrWhiteSpace(info.InformationalVersion))
                    {
                        string ver = info.InformationalVersion.Trim();
                        if (ver.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                        {
                            ver = ver.Substring(1);
                        }
                        if (!string.IsNullOrEmpty(ver))
                        {
                            return ver;
                        }
                    }
                }
            }
            catch
            {
            }
            return SourceVersion;
        }
    }
}
