using System;
using System.Collections.Generic;

namespace CpaManager
{
    public static class WindowStateUtil
    {
        public static bool ValidWindowState(Dictionary<string, object> value)
        {
            if (value == null) return false;
            long? w = JsonUtil.GetLong(value, "width");
            long? h = JsonUtil.GetLong(value, "height");
            long? x = JsonUtil.GetLong(value, "x");
            long? y = JsonUtil.GetLong(value, "y");
            if (!w.HasValue || !h.HasValue || !x.HasValue || !y.HasValue) return false;
            if (w.Value <= 0 || h.Value <= 0) return false;
            object maxObj;
            if (value.TryGetValue("maximized", out maxObj) && !(maxObj is bool)) return false;
            return true;
        }

        public static Dictionary<string, object> RestoreWindowState(Dictionary<string, object> value, int left, int top, int right, int bottom)
        {
            int availableWidth = Math.Max(1, right - left - 32);
            int availableHeight = Math.Max(1, bottom - top - 56);
            bool valid = ValidWindowState(value);
            int width = valid
                ? Math.Min(availableWidth, Math.Max(Math.Min(800, availableWidth), JsonUtil.GetInt(value, "width", 940)))
                : Math.Min(940, availableWidth);
            int height = valid
                ? Math.Min(availableHeight, Math.Max(Math.Min(730, availableHeight), JsonUtil.GetInt(value, "height", 820)))
                : Math.Min(820, availableHeight);
            int x = valid ? JsonUtil.GetInt(value, "x", left) : left + (right - left - width - 16) / 2;
            int y = valid ? JsonUtil.GetInt(value, "y", top) : top + (bottom - top - height - 40) / 2;
            bool maximized = valid && JsonUtil.GetBool(value, "maximized", false);
            Dictionary<string, object> res = new Dictionary<string, object>(StringComparer.Ordinal);
            res["width"] = (long)width;
            res["height"] = (long)height;
            res["x"] = (long)Math.Max(left, Math.Min(x, right - width - 16));
            res["y"] = (long)Math.Max(top, Math.Min(y, bottom - height - 40));
            res["maximized"] = maximized;
            return res;
        }
    }
}
