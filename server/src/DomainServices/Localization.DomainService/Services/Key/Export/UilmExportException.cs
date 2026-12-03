namespace Localization.DomainService.Services
{
    /// <summary>
    /// An expected export failure: carries the <see cref="UilmExportErrorCodes"/> code and the English message stored on
    /// the record and sent in the notification. The worker reports it without rethrowing.
    /// </summary>
    public sealed class UilmExportException : Exception
    {
        public UilmExportException(string code)
            : this(code, UilmExportErrorCodes.MessageFor(code))
        {
        }

        public UilmExportException(string code, string message)
            : base(UilmExportErrorCodes.Limit(message))
        {
            Code = code;
        }

        public UilmExportException(string code, string message, Exception innerException)
            : base(UilmExportErrorCodes.Limit(message), innerException)
        {
            Code = code;
        }

        public UilmExportException()
            : this(UilmExportErrorCodes.InternalError)
        {
        }

        public UilmExportException(string code, Exception innerException)
            : this(code, UilmExportErrorCodes.MessageFor(code), innerException)
        {
        }

        public string Code { get; }
    }
}
