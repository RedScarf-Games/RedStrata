using System;

namespace RedStrata.Fonts;

/// <summary>The CFF standard encoding: character code to string identifier.</summary>
internal static class StandardEncoding
{
    /// <summary>Codes from 161 on; 0 marks a code without a character.</summary>
    private static readonly byte[] High =
    [
        96, 97, 98, 99, 100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 0, 111, 112, 113, 114, 0, 115, 116, 117, 118, 119,
        120, 121, 122, 0, 123, 0, 124, 125, 126, 127, 128, 129, 130, 131, 0, 132, 133, 0, 134, 135, 136, 137, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 138, 0, 139, 0, 0, 0, 0, 140, 141, 142, 143, 0, 0, 0, 0, 0, 144, 0, 0, 0, 145, 0, 0, 146, 147,
        148, 149,
    ];

    public static int Sid(int code) =>
        code is >= 32 and <= 126 ? code - 31
        : code >= 161 && code - 161 < High.Length ? High[code - 161]
        : 0;
}
