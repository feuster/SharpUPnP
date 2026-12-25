namespace Upnp.Server;

/// <summary>Who may add and delete files in the media folders, and how. All of it is off by default.</summary>
public sealed class FileAccessOptions
{
    /// <summary>The web interface can upload and delete files.</summary>
    public bool WebUpload { get; set; }

    /// <summary>An FTP server over the media folders.</summary>
    public bool Ftp { get; set; }

    /// <summary>The port of the FTP server.</summary>
    public int FtpPort { get; set; } = OperatingSystem.IsWindows() ? 21 : 2121;

    /// <summary>Also takes logins without TLS, for clients that have none, such as the Windows Explorer. Password
    /// and files then cross the network readable.</summary>
    public bool FtpPlain { get; set; }

    /// <summary>The user name, for both.</summary>
    public string User { get; set; } = "";

    /// <summary>The password, as <c>PasswordHash.Create</c> makes it.</summary>
    public string PasswordHash { get; set; } = "";
}
