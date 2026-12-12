using System;
using System.Globalization;
using System.Text;

namespace CpaManager
{
    internal enum LogLevel { Info, Warning, Error }

    internal sealed class LogEntry
    {
        public readonly DateTime Timestamp = DateTime.Now;
        public readonly LogLevel Level;
        public readonly string Source;
        public readonly string Message;
        public readonly FailureKind? Category;

        public LogEntry(LogLevel level, string source, string message, FailureKind? category = null)
        {
            Level = level;
            Source = source;
            Message = message;
            Category = category;
        }

        private string CategoryLabel()
        {
            switch (Category)
            {
                case FailureKind.Cancelled: return "取消";
                case FailureKind.Validation: return "校验";
                case FailureKind.Permission: return "权限";
                case FailureKind.Timeout: return "超时";
                case FailureKind.Network: return "网络";
                case FailureKind.Storage: return "文件";
                case FailureKind.System: return "系统";
                case FailureKind.Operation: return "操作";
                default: return "异常";
            }
        }

        public string Format()
        {
            string level = Level == LogLevel.Error ? "错误" : Level == LogLevel.Warning ? "警告" : "信息";
            string prefix = Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " [" + level + "] [" + Source + "] ";
            if (Category.HasValue) prefix += "[" + CategoryLabel() + "] ";
            var output = new StringBuilder();
            foreach (string line in Message.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(line)) output.Append(prefix).AppendLine(line.Trim());
            }
            return output.ToString();
        }
    }

    internal sealed class OperationLog
    {
        private readonly string _source;
        private readonly Action<LogEntry> _write;
        private readonly Action<string, string> _notify;

        public OperationLog(string source, Action<LogEntry> write, Action<string, string> notify)
        {
            _source = source;
            _write = write;
            _notify = notify;
        }

        public OperationLog ForSource(string source)
        {
            return new OperationLog(source, _write, _notify);
        }

        public void Info(string message)
        {
            if (!string.IsNullOrWhiteSpace(message)) _write(new LogEntry(LogLevel.Info, _source, message));
        }

        public void Warn(string message)
        {
            if (!string.IsNullOrWhiteSpace(message)) _write(new LogEntry(LogLevel.Warning, _source, message));
        }

        public string Report(string context, Exception error, bool notify = false)
        {
            return Report(context, OperationFailure.FromException(error), notify);
        }

        public string Report(string context, OperationFailure failure, bool notify = false)
        {
            string status = string.IsNullOrEmpty(context) ? failure.Message : context + "：" + failure.Message;
            LogLevel level = failure.IsCancelled ? LogLevel.Info :
                failure.Kind == FailureKind.Validation ? LogLevel.Warning : LogLevel.Error;
            string record = failure.Detail == null ? status : status + "（原因：" + failure.Detail + "）";
            _write(new LogEntry(level, _source, record, failure.Kind));
            if (notify && !failure.IsCancelled && _notify != null)
                _notify(string.IsNullOrEmpty(context) ? _source : _source + " " + context, failure.Message);
            return status;
        }
    }
}
