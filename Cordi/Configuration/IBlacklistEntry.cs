using System;
using System.Collections.Generic;

namespace Cordi.Configuration;

public interface IBlacklistEntry
{
    string Name { get; set; }
    string World { get; set; }
    bool DisableDiscord { get; set; }
}

public static class BlacklistEntries
{
    public static T? Find<T>(List<T> list, string name, string world) where T : class, IBlacklistEntry =>
        list.Find(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)
                           && (string.IsNullOrEmpty(entry.World) || string.Equals(entry.World, world, StringComparison.OrdinalIgnoreCase)));

    public static bool TryAdd<T>(List<T> list, string name, string world, Func<string, string, T> create)
        where T : IBlacklistEntry
    {
        name = name.Trim();
        world = world.Trim();
        if (name.Length == 0) return false;

        if (list.Exists(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(entry.World, world, StringComparison.OrdinalIgnoreCase)))
            return false;

        list.Add(create(name, world));
        return true;
    }
}
