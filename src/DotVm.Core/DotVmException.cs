namespace DotVm.Core;

/// <summary>Process exit codes. Stable: scripts may depend on them.</summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int Error = 1;
    public const int InvalidInput = 2;
    public const int NotFound = 3;
    public const int NeedsAdmin = 4;
    public const int Refused = 5;
    public const int VerificationFailed = 6;
    public const int UnsupportedPlatform = 7;
    public const int Cancelled = 130;
}

/// <summary>An expected failure with a user-facing message and a specific exit code.</summary>
public class DotVmException : Exception
{
    public DotVmException(string message, int exitCode = ExitCodes.Error, Exception? inner = null)
        : base(message, inner)
    {
        ExitCode = exitCode;
    }

    public DotVmException()
        : this("dotvm failed.")
    {
    }

    public DotVmException(string message)
        : this(message, ExitCodes.Error)
    {
    }

    public DotVmException(string message, Exception innerException)
        : this(message, ExitCodes.Error, innerException)
    {
    }

    public int ExitCode { get; }
}
