using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LGLauncher;

internal sealed class GameOwnerException(string path) : IOException(
    $"The archive cannot preserve the Windows owner at {path}. " +
    "For files in the selected game folder, reopen Archive and enable 'Use my Windows account as owner on restore' to continue.")
{
    internal string SourcePath { get; } = path;
}

internal static class GameArchiveAccessControl
{
    private const int MaximumDescriptorBytes = 16 * 1024;

    internal static bool HasReproducibleOwner(string path, bool directory)
    {
        if (!OperatingSystem.IsWindows())
            return true;

        using var identity = WindowsIdentity.GetCurrent();
        var security = ReadSecurity(path, directory, AccessControlSections.Owner);
        return MatchesOwner(security, identity);
    }

    internal static string? ReadSource(string path, bool directory, bool allowGameOwnerReplacement = false)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        using var identity = WindowsIdentity.GetCurrent();
        var security = ReadSecurity(path, directory, AccessControlSections.Access | AccessControlSections.Owner);
        RequireSourceOwner(security, identity, path, allowGameOwnerReplacement);

        try
        {
            var descriptor = GetExplicitDescriptor(security);
            if (descriptor == null)
                return null;
            ValidateDescriptor(descriptor, directory, identity);
            if (!security.AreAccessRulesCanonical)
                throw new InvalidDataException("The access rules are not in canonical order.");
            return Encode(descriptor);
        }
        catch (InvalidDataException error)
        {
            throw new IOException($"The archive cannot preserve the access permissions at {path}: {error.Message}", error);
        }
    }

    internal static void Validate(string encoded, bool directory)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidDataException("The archive permissions require Windows.");
        using var identity = WindowsIdentity.GetCurrent();
        ValidateDescriptor(Decode(encoded), directory, identity);
    }

    internal static void Restore(string path, bool directory, string encoded)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidDataException("The archive permissions require Windows.");

        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(path)!);
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new IOException($"The destination changed before restoring archived permissions: {path}");
        var desired = Decode(encoded);
        var security = ReadSecurity(path, directory, AccessControlSections.Access);
        var acl = desired.DiscretionaryAcl!;
        if (!desired.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected))
        {
            var existing = ReadDescriptor(security).DiscretionaryAcl;
            if (existing != null)
            {
                foreach (GenericAce inherited in existing)
                {
                    if (inherited.IsInherited)
                        acl.InsertAce(acl.Count, inherited);
                }
            }
        }

        var buffer = new byte[desired.BinaryLength];
        desired.GetBinaryForm(buffer, 0);
        security.SetSecurityDescriptorBinaryForm(buffer, AccessControlSections.Access);
        if (directory)
            new DirectoryInfo(path).SetAccessControl((DirectorySecurity)security);
        else
            new FileInfo(path).SetAccessControl((FileSecurity)security);

        var actual = GetExplicitDescriptor(ReadSecurity(path, directory, AccessControlSections.Access));
        if (actual == null || !StringComparer.Ordinal.Equals(Encode(actual), encoded))
            throw new IOException($"The destination could not preserve the archived access permissions: {path}");
    }

    [SupportedOSPlatform("windows")]
    private static FileSystemSecurity ReadSecurity(string path, bool directory, AccessControlSections sections) =>
        directory ? new DirectoryInfo(path).GetAccessControl(sections) : new FileInfo(path).GetAccessControl(sections);

    [SupportedOSPlatform("windows")]
    private static bool MatchesOwner(FileSystemSecurity security, WindowsIdentity identity) =>
        security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
        (Equals(owner, identity.User) || Equals(owner, identity.Owner));

    [SupportedOSPlatform("windows")]
    internal static void RequireSourceOwner(FileSystemSecurity security, WindowsIdentity identity, string path,
        bool allowGameOwnerReplacement)
    {
        if (!allowGameOwnerReplacement && !MatchesOwner(security, identity))
            throw new GameOwnerException(path);
    }

    [SupportedOSPlatform("windows")]
    private static RawSecurityDescriptor ReadDescriptor(FileSystemSecurity security) =>
        new(security.GetSecurityDescriptorBinaryForm(), 0);

    [SupportedOSPlatform("windows")]
    private static RawSecurityDescriptor? GetExplicitDescriptor(FileSystemSecurity security)
    {
        var source = ReadDescriptor(security);
        if (source.DiscretionaryAcl is not { } existing)
            throw new InvalidDataException("An absent discretionary ACL is unsupported.");

        var protectedAcl = source.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected);
        var acl = new RawAcl(GenericAcl.AclRevision, existing.Count);
        foreach (GenericAce ace in existing)
        {
            if (!ace.IsInherited)
                acl.InsertAce(acl.Count, ace);
            else if (protectedAcl)
                throw new InvalidDataException("A protected ACL contains inherited access rules.");
        }

        if (acl.Count == 0 && !protectedAcl)
            return null;
        var flags = ControlFlags.DiscretionaryAclPresent;
        if (protectedAcl)
            flags |= ControlFlags.DiscretionaryAclProtected;
        return new RawSecurityDescriptor(flags, null, null, null, acl);
    }

    [SupportedOSPlatform("windows")]
    private static string Encode(RawSecurityDescriptor descriptor)
    {
        if (descriptor.BinaryLength > MaximumDescriptorBytes)
            throw new InvalidDataException("The access permissions are too large.");
        var bytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(bytes, 0);
        return Convert.ToBase64String(bytes);
    }

    [SupportedOSPlatform("windows")]
    private static RawSecurityDescriptor Decode(string encoded)
    {
        var maximumEncoded = (MaximumDescriptorBytes + 2) / 3 * 4;
        if (encoded.Length < 28 || encoded.Length > maximumEncoded)
            throw new InvalidDataException("The access permissions have an invalid length.");
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            var descriptor = new RawSecurityDescriptor(bytes, 0);
            if (!StringComparer.Ordinal.Equals(Encode(descriptor), encoded))
                throw new InvalidDataException("The access permissions contain unexpected descriptor data.");
            return descriptor;
        }
        catch (Exception error) when (error is FormatException or ArgumentException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The access permissions are malformed.", error);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ValidateDescriptor(RawSecurityDescriptor descriptor, bool directory, WindowsIdentity identity)
    {
        const ControlFlags descriptorFlags = ControlFlags.SelfRelative | ControlFlags.DiscretionaryAclPresent |
            ControlFlags.DiscretionaryAclProtected;
        const AceFlags inheritance = AceFlags.ContainerInherit | AceFlags.ObjectInherit |
            AceFlags.InheritOnly | AceFlags.NoPropagateInherit;
        const uint genericRights = 0xf0000000;
        if (descriptor.Owner != null || descriptor.Group != null || descriptor.SystemAcl != null ||
            (descriptor.ControlFlags & ~descriptorFlags) != 0 ||
            descriptor.DiscretionaryAcl is not { Count: > 0 } acl || acl.Revision != GenericAcl.AclRevision)
            throw new InvalidDataException("Only explicit Windows discretionary access permissions are supported.");

        var protectedAcl = descriptor.ControlFlags.HasFlag(ControlFlags.DiscretionaryAclProtected);
        var principal = protectedAcl ? new WindowsPrincipal(identity) : null;
        var localRights = 0;
        var containerRights = 0;
        var objectRights = 0;
        foreach (GenericAce rule in acl)
        {
            var allowedFlags = directory ? inheritance : AceFlags.None;
            if (rule is not CommonAce { AceType: AceType.AccessAllowed, IsCallback: false } ace ||
                (ace.AceFlags & ~allowedFlags) != 0 || ace.AccessMask == 0 ||
                ((uint)ace.AccessMask & ~(genericRights | (uint)FileSystemRights.FullControl)) != 0)
                throw new InvalidDataException("The ACL contains an unsupported access rule.");

            if (principal == null ||
                (!Equals(ace.SecurityIdentifier, identity.User) && !principal.IsInRole(ace.SecurityIdentifier)))
                continue;
            var rights = MapFileRights((uint)ace.AccessMask);
            if (!ace.AceFlags.HasFlag(AceFlags.InheritOnly))
                localRights |= rights;
            if (ace.AceFlags.HasFlag(AceFlags.NoPropagateInherit))
                continue;
            if (ace.AceFlags.HasFlag(AceFlags.ContainerInherit)) containerRights |= rights;
            if (ace.AceFlags.HasFlag(AceFlags.ObjectInherit)) objectRights |= rights;
        }

        if (protectedAcl && (!CanMaintain(localRights) ||
            (directory && (!CanMaintain(containerRights) || !CanMaintain(objectRights)))))
            throw new InvalidDataException("Protected permissions must let the current account manage the file or directory tree.");
    }

    [SupportedOSPlatform("windows")]
    private static int MapFileRights(uint mask)
    {
        var rights = (FileSystemRights)(mask & (uint)FileSystemRights.FullControl);
        if ((mask & 0x80000000) != 0) rights |= FileSystemRights.Read | FileSystemRights.Synchronize;
        if ((mask & 0x40000000) != 0) rights |= FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;
        if ((mask & 0x20000000) != 0) rights |= FileSystemRights.ExecuteFile | FileSystemRights.ReadAttributes |
            FileSystemRights.ReadPermissions | FileSystemRights.Synchronize;
        if ((mask & 0x10000000) != 0) rights |= FileSystemRights.FullControl;
        return (int)rights;
    }

    [SupportedOSPlatform("windows")]
    private static bool CanMaintain(int mask)
    {
        const FileSystemRights required = FileSystemRights.Modify | FileSystemRights.Synchronize;
        return (mask & (int)required) == (int)required;
    }
}
