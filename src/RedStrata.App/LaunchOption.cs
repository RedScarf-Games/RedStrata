using System;

namespace RedStrata.App;

/// <summary>
/// An option that a game adds to those of <see cref="LaunchOptions"/>. List it in <see cref="GameSettings.Options"/> and read it with
/// <see cref="LaunchOptions.ValueOf"/> or <see cref="LaunchOptions.Has"/>.
/// </summary>
public sealed record LaunchOption
{
    /// <param name="name">Two hyphens and then lower-case letters, digits and single hyphens, such as <c>--join</c>.</param>
    /// <param name="value">What the value is, for the help, such as <c>address:port</c>. Null: the option has no value.</param>
    /// <param name="help">One line that says what it does.</param>
    public LaunchOption(string name, string? value, string help)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(help);
        if (!IsName(name))
        {
            throw new ArgumentException($"'{name}' is no name of an option, such as --join.", nameof(name));
        }

        if (value is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
        }

        (Name, Value, Help) = (name, value, help);
    }

    public string Name { get; }

    /// <summary>What the value is, or null for an option without a value.</summary>
    public string? Value { get; }

    public string Help { get; }

    internal string Form => Value is null ? Name : $"{Name} <{Value}>";

    private static bool IsName(string name)
    {
        if (name.Length < 3 || !name.StartsWith("--", StringComparison.Ordinal) || name[^1] == '-')
        {
            return false;
        }

        for (int i = 2; i < name.Length; i++)
        {
            if (!char.IsAsciiLetterLower(name[i]) && !char.IsAsciiDigit(name[i]) && (name[i] != '-' || name[i - 1] == '-'))
            {
                return false;
            }
        }

        return true;
    }
}
