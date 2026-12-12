using System.Collections.Generic;

namespace CpaManager
{
    public sealed class ManagerReleaseInfo
    {
        public readonly string Tag;
        public readonly string PackageUrl;
        public readonly string ChecksumsUrl;

        public ManagerReleaseInfo(string tag, string packageUrl, string checksumsUrl)
        {
            Tag = tag;
            PackageUrl = packageUrl;
            ChecksumsUrl = checksumsUrl;
        }

        internal static ManagerReleaseInfo FromSettings(List<object> values)
        {
            if (values == null || values.Count < 3 || !(values[0] is string) || !(values[1] is string) || !(values[2] is string))
                return null;
            return new ManagerReleaseInfo((string)values[0], (string)values[1], (string)values[2]);
        }

        internal List<object> ToSettings()
        {
            return new List<object> { Tag, PackageUrl, ChecksumsUrl };
        }
    }
}
