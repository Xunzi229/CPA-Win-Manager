using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;

namespace CpaManager
{
    internal enum FailureKind
    {
        Cancelled, Validation, Permission, Timeout, Network, Storage, System, Operation, Unexpected
    }

    internal sealed class OperationFailure
    {
        public readonly FailureKind Kind;
        public readonly string Message;
        public readonly string Detail;
        public bool IsCancelled { get { return Kind == FailureKind.Cancelled; } }

        public OperationFailure(FailureKind kind, string message, string detail = null)
        {
            Kind = kind;
            Message = string.IsNullOrWhiteSpace(message) ? (IsCancelled ? "任务已取消。" : "操作未完成。") : message;
            Detail = detail;
        }

        public static OperationFailure FromException(Exception error)
        {
            if (error == null) throw new ArgumentNullException("error");
            var aggregate = error as AggregateException;
            if (aggregate != null)
            {
                OperationFailure cancelled = null;
                foreach (Exception inner in aggregate.Flatten().InnerExceptions)
                {
                    OperationFailure failure = FromException(inner);
                    if (!failure.IsCancelled) return failure;
                    cancelled = failure;
                }
                if (cancelled != null) return cancelled;
            }
            string cause = error.GetBaseException().Message;
            string detail = !string.IsNullOrWhiteSpace(cause) && !error.Message.Contains(cause) ? cause : null;
            return new OperationFailure(Classify(error), error.Message, detail);
        }

        private static FailureKind Classify(Exception error)
        {
            if (error is DownloadCancelled || error is OperationCanceledException) return FailureKind.Cancelled;
            for (Exception cause = error; cause != null; cause = cause.InnerException)
            {
                if (cause is UnauthorizedAccessException || cause is SecurityException) return FailureKind.Permission;
                if (cause is TimeoutException) return FailureKind.Timeout;
                var http = cause as HttpStatusException;
                if (http != null) return http.StatusCode == 408 || http.StatusCode == 504 ? FailureKind.Timeout : FailureKind.Network;
                var web = cause as WebException;
                if (web != null) return web.Status == WebExceptionStatus.Timeout ? FailureKind.Timeout : FailureKind.Network;
                var socket = cause as SocketException;
                if (socket != null) return socket.SocketErrorCode == SocketError.TimedOut ? FailureKind.Timeout : FailureKind.Network;
                var native = cause as Win32Exception;
                if (native != null) return native.NativeErrorCode == 5 ? FailureKind.Permission : FailureKind.System;
                if (cause is ExternalException) return FailureKind.System;
                if (cause is ArgumentException || cause is FormatException || cause is InvalidDataException) return FailureKind.Validation;
                if (cause is BackupCleanupError) return FailureKind.Storage;
            }
            if (error is IOException || error.GetBaseException() is IOException) return FailureKind.Storage;
            return error is InvalidOperationException ? FailureKind.Operation : FailureKind.Unexpected;
        }
    }
}
