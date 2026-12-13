using System.Buffers.Binary;
using System.Net.Sockets;

namespace AiFortress;

/// <summary>Who is on the other end of a Unix domain socket, as the kernel reports it.</summary>
internal static class PeerCredentials
{
    // Linux: getsockopt(SOL_SOCKET, SO_PEERCRED) fills struct ucred { pid_t pid; uid_t uid; gid_t gid; }.
    private const int LinuxSolSocket = 1;
    private const int LinuxSoPeerCred = 17;

    // macOS: getsockopt(SOL_LOCAL, LOCAL_PEERCRED) fills struct xucred { u_int version; uid_t uid; short ngroups; gid_t groups[16]; }.
    private const int MacSolLocal = 0;
    private const int MacLocalPeerCred = 1;

    public static uint GetUserId(Socket socket)
    {
        Span<byte> buffer = stackalloc byte[76];
        int length;
        if (OperatingSystem.IsMacOS())
        {
            length = socket.GetRawSocketOption(MacSolLocal, MacLocalPeerCred, buffer);
            if (length < 8)
                throw new IOException("The connecting process could not be identified.");
            return BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        }

        length = socket.GetRawSocketOption(LinuxSolSocket, LinuxSoPeerCred, buffer[..12]);
        if (length < 12)
            throw new IOException("The connecting process could not be identified.");
        return BitConverter.ToUInt32(buffer[4..8]);
    }
}

/// <summary>
/// Decides who may change settings or stop protection: root, and members of the administrator groups (sudo on
/// Debian and Ubuntu, wheel on Fedora and Arch, admin on macOS). Group membership comes from `id`, so users from LDAP
/// or other directory services are covered too.
/// </summary>
internal sealed class AdministratorPolicy(ICommandRunner commands)
{
    internal static readonly string[] AdministratorGroups = ["sudo", "wheel", "admin"];

    public async Task<bool> CanModifyAsync(uint userId)
    {
        if (userId == 0)
            return true;
        var result = await commands.RunAsync("id", ["-Gn", userId.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return result.ExitCode == 0 && result.Output.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(group => AdministratorGroups.Contains(group, StringComparer.Ordinal));
    }
}
