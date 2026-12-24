using System;
using System.Collections.Generic;

namespace Cordi.Services.Chatbox;

public sealed record StatDay(DateTime Day, long Count);

public sealed record StatCount(string Label, long Count);

public sealed record ChatboxMessageStats(
    long Total,
    IReadOnlyList<StatDay> Days,
    IReadOnlyList<StatCount> TopChannels,
    IReadOnlyList<StatCount> TopPeople)
{
    public static readonly ChatboxMessageStats Empty = new(0, [], [], []);
}
