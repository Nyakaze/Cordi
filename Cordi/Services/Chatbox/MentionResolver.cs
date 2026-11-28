using System;
using System.Collections.Generic;
using System.Linq;

namespace Cordi.Services.Chatbox;

public sealed class MentionResolver
{
    public string? LocalFullName { get; set; }
    public IReadOnlyCollection<string> LocalNameParts { get; set; } = Array.Empty<string>();
    public ulong SelfDiscordId { get; set; }
    public IReadOnlyCollection<string> Keywords { get; set; } = Array.Empty<string>();
    public IReadOnlyCollection<string> KnownNames { get; set; } = Array.Empty<string>();

    public Func<ulong, string?>? ResolveUser { get; set; }
    public Func<ulong, string?>? ResolveRole { get; set; }
    public Func<ulong, string?>? ResolveChannel { get; set; }
    public Func<string, string?>? ResolveEmoteByName { get; set; }
    public Func<ulong, string?>? ResolveEmoteNameById { get; set; }

    public bool MatchOwnName { get; set; } = true;
    public bool MatchOwnNameParts { get; set; } = true;

    public bool IsSelfUser(ulong id) => SelfDiscordId != 0 && id == SelfDiscordId;

    public bool TargetsMe(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        if (MatchOwnName && !string.IsNullOrEmpty(LocalFullName)
            && string.Equals(name, LocalFullName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (MatchOwnNameParts && LocalNameParts.Any(part =>
                !string.IsNullOrWhiteSpace(part)
                && string.Equals(name, part, StringComparison.OrdinalIgnoreCase)))
            return true;

        return Keywords.Any(keyword =>
            !string.IsNullOrWhiteSpace(keyword)
            && string.Equals(name, keyword.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public bool TryMatchPlainName(string content, int atIndex, out int length, out string name, out bool targetsMe)
    {
        length = 0;
        name = string.Empty;
        targetsMe = false;

        foreach (var candidate in Candidates())
        {
            if (candidate.Length <= length || !MatchesAt(content, atIndex, candidate)) continue;

            length = candidate.Length;
            name = candidate;
            targetsMe = TargetsMe(candidate);
        }

        return length > 0;
    }

    public bool TryMatchOwnWord(string content, int index, out int length)
    {
        length = 0;
        if (index > 0 && IsNameChar(content[index - 1])) return false;

        foreach (var candidate in Candidates())
        {
            if (candidate.Length <= length || !MatchesAt(content, index, candidate) || !TargetsMe(candidate)) continue;

            length = candidate.Length;
        }

        return length > 0;
    }

    private static bool MatchesAt(string content, int index, string candidate)
    {
        if (candidate.Length == 0 || index + candidate.Length > content.Length) return false;
        if (string.Compare(content, index, candidate, 0, candidate.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;

        var end = index + candidate.Length;
        return end >= content.Length || !IsNameChar(content[end]);
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '\'';

    private IEnumerable<string> Candidates()
    {
        if (!string.IsNullOrEmpty(LocalFullName)) yield return LocalFullName!;

        foreach (var part in LocalNameParts)
            if (!string.IsNullOrWhiteSpace(part))
                yield return part;

        foreach (var keyword in Keywords)
            if (!string.IsNullOrWhiteSpace(keyword))
                yield return keyword.Trim();

        foreach (var known in KnownNames)
            if (!string.IsNullOrWhiteSpace(known))
                yield return known;
    }
}
