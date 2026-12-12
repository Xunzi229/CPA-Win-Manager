using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CpaManager
{
    public static class AppPaths
    {
        private static string _rootOverride;

        public static string Root
        {
            get
            {
                if (!string.IsNullOrEmpty(_rootOverride))
                {
                    return _rootOverride;
                }
                string exe = ExecutablePath;
                return Path.GetDirectoryName(exe);
            }
            set
            {
                _rootOverride = string.IsNullOrEmpty(value) ? null : Path.GetFullPath(value);
            }
        }

        public static string ExecutablePath
        {
            get
            {
                try
                {
                    Assembly asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
                    if (asm != null && !string.IsNullOrEmpty(asm.Location))
                    {
                        return Path.GetFullPath(asm.Location);
                    }
                }
                catch
                {
                }
                return Path.GetFullPath(Process.GetCurrentProcess().MainModule.FileName);
            }
        }

        public static ImageSource LoadEmbeddedIcon()
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                string[] names = asm.GetManifestResourceNames();
                string target = null;
                for (int i = 0; i < names.Length; i++)
                {
                    if (names[i].EndsWith("app-icon.ico", StringComparison.OrdinalIgnoreCase))
                    {
                        target = names[i];
                        break;
                    }
                }
                if (target != null)
                {
                    using (Stream s = asm.GetManifestResourceStream(target))
                    {
                        if (s != null)
                        {
                            BitmapDecoder decoder = BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                            if (decoder.Frames.Count > 0)
                            {
                                BitmapFrame best = decoder.Frames[0];
                                for (int i = 1; i < decoder.Frames.Count; i++)
                                {
                                    if (decoder.Frames[i].PixelWidth > best.PixelWidth)
                                    {
                                        best = decoder.Frames[i];
                                    }
                                }
                                best.Freeze();
                                return best;
                            }
                        }
                    }
                }
                string diskIcon = Path.Combine(Root, "assets", "app-icon.ico");
                if (File.Exists(diskIcon))
                {
                    using (FileStream fs = File.OpenRead(diskIcon))
                    {
                        BitmapDecoder decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        if (decoder.Frames.Count > 0)
                        {
                            BitmapFrame frame = decoder.Frames[0];
                            frame.Freeze();
                            return frame;
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }
}
