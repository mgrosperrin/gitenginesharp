namespace GitEngineSharp.Files;

/// <summary>The permissions of the files of a repository that several users share: "core.sharedRepository".</summary>
internal sealed class SharedPermissions
{
    private const int GroupAccess = 0x1B0; // 0660
    private const int EveryoneAccess = 0x1B4; // 0664
    private const int AllAccess = 0x1FF; // 0777

    private readonly int _access;
    private readonly bool _isExact;

    private SharedPermissions(string text, int access, bool isExact)
    {
        ConfigurationText = text;
        _access = access;
        _isExact = isExact;
    }

    /// <summary>The value that Git writes in the configuration of a new repository.</summary>
    public string ConfigurationText { get; }

    /// <summary>Reads the value of "core.sharedRepository".</summary>
    /// <returns>The permissions, or null if they only depend on the user, which is the default.</returns>
    /// <exception cref="GitInvalidDataException">The value is invalid.</exception>
    public static SharedPermissions? Read(GitConfiguration configuration)
    {
        const string Key = "core.sharedRepository";
        if (configuration.GetAll(Key) is not [.., var entry])
        {
            return null;
        }

        switch (entry.Value)
        {
            case null or "group":
                return CreateGroup();
            case "umask":
                return null;
            case "all" or "world" or "everybody":
                return CreateEveryone();
        }

        if (entry.Value.Length > 0 && entry.Value.All(c => c is >= '0' and <= '7'))
        {
            var number = entry.Value.Length > 6 ? int.MaxValue : Convert.ToInt32(entry.Value, 8);
            const int OwnerAccess = 0x180; // 0600
            return number switch
            {
                0 => null,
                1 => CreateGroup(),
                2 => CreateEveryone(),

                // The owner must be able to read and write.
                _ when (number & OwnerAccess) == OwnerAccess && number <= AllAccess =>
                    new SharedPermissions($"0{Convert.ToString(number & 0x1B6, 8)}", number & 0x1B6, isExact: true),
                _ => throw CreateInvalidValue(),
            };
        }

        return Configuration.ConfigurationValue.ParseBoolean(entry.Value) switch
        {
            true => CreateGroup(),
            false => null,
            null => throw CreateInvalidValue(),
        };

        static SharedPermissions CreateGroup() => new("1", GroupAccess, isExact: false);
        static SharedPermissions CreateEveryone() => new("2", EveryoneAccess, isExact: false);
        static GitInvalidDataException CreateInvalidValue() => new($"The value of '{Key}' is invalid.");
    }

    /// <summary>Changes the permissions of a file or directory that was just created. Does nothing on Windows, as Git.</summary>
    public void Apply(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const int Write = 0x92; // 0222
        const int Read = 0x124; // 0444
        var mode = (int)File.GetUnixFileMode(path);
        var access = _access;
        if ((mode & (int)UnixFileMode.UserWrite) == 0)
        {
            access &= ~Write;
        }

        if ((mode & (int)UnixFileMode.UserExecute) != 0)
        {
            // Those who can read a program or a directory can also use it.
            access |= (access & Read) >> 2;
        }

        var changed = (_isExact ? mode & ~AllAccess : mode) | access;
        if (Directory.Exists(path))
        {
            // What is created in the directory will belong to the same group.
            changed |= (int)UnixFileMode.SetGroup;
        }

        if (changed != mode)
        {
            File.SetUnixFileMode(path, (UnixFileMode)changed);
        }
    }

}
