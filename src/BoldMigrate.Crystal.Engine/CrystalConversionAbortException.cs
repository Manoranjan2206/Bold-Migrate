using System;

namespace BoldReports.Convertor.CrystalReportToSSRS
{
    /// <summary>
    /// Raised when a fatal conversion precondition fails (missing runtime, bitness mismatch, invalid license)
    /// so library/worker callers can report a structured error instead of terminating the host process.
    /// </summary>
    public sealed class CrystalConversionAbortException : InvalidOperationException
    {
        public CrystalConversionAbortException(string errorCode, string message)
            : base(message)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "CR-ABORT" : errorCode;
        }

        public CrystalConversionAbortException(string errorCode, string message, Exception innerException)
            : base(message, innerException)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? "CR-ABORT" : errorCode;
        }

        public string ErrorCode { get; }
    }
}
