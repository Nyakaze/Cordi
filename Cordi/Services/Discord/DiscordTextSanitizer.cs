using System.Globalization;
using System.Text;

namespace Cordi.Services.Discord;

public static class DiscordTextSanitizer
{
    public static string Sanitize(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var sb = new StringBuilder(input.Length);

        foreach (var c in input)
        {
            if (c is < '' or > '')
                sb.Append(c);
            else
                AppendIcon(sb, c);
        }

        return sb.ToString();
    }

    private static void AppendIcon(StringBuilder sb, char icon)
    {
        switch (icon)
        {
            case >= '' and <= '':
                sb.Append((char)('A' + (icon - '')));
                break;
            case >= '' and <= '':
                sb.Append((char)('0' + (icon - '')));
                break;
            case >= '' and <= '':
                sb.Append((char)('0' + (icon - '')));
                break;
            case >= '' and <= '':
                sb.Append((icon - '').ToString(CultureInfo.InvariantCulture));
                break;
            case >= '' and <= '':
                sb.Append((char)('1' + (icon - '')));
                break;
            case '':
                sb.Append('+');
                break;
            case '':
                sb.Append('?');
                break;
        }
    }
}
