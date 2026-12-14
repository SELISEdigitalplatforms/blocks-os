namespace Blocks.DataTransfer;

/// <summary>
/// A request error or a job reason code with its HTTP status and values. The message is the code only: no item
/// content, secret value or file content is ever put in it.
/// </summary>
public sealed class DataTransferException : Exception
{
    public DataTransferException(string code, int status, IReadOnlyDictionary<string, object?>? values = null)
        : base(code)
    {
        Code = code;
        Status = status;
        Values = values;
    }

    public DataTransferException()
        : this(string.Empty, 500)
    {
    }

    public DataTransferException(string message)
        : this(message, 500)
    {
    }

    public DataTransferException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = message;
        Status = 500;
    }

    public string Code { get; }

    public int Status { get; }

    public IReadOnlyDictionary<string, object?>? Values { get; }
}
