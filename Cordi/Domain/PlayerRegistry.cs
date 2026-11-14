using Cordi.Core.Caching;

namespace Cordi.Domain;

public sealed class PlayerRegistry
{
    private readonly Cache<string, Player> _players;
    private readonly CharacterStore _characters;

    public PlayerRegistry(ICacheRegistry registry, CharacterStore characters)
    {
        _players = new Cache<string, Player>("players", registry, maxSize: 2000);
        _characters = characters;
    }

    public int Count => _players.Count;

    public Player Intern(Player candidate)
    {
        var key = KeyFor(candidate.Name, candidate.World);
        if (key.Length <= 1) return candidate;

        if (_players.TryGet(key, out var known))
        {
            known.MergeFrom(candidate);
            return known;
        }

        _players.Set(key, candidate);
        return candidate;
    }

    public CharacterRecord RecordFor(string name, string world) =>
        name.Length == 0 ? new CharacterRecord(name, world) : _characters.For(name, world);

    public bool TryGet(string name, string world, out Player player) =>
        _players.TryGet(KeyFor(name, world), out player);

    public void Clear() => _players.Clear();

    private static string KeyFor(string name, string world) =>
        $"{name}@{world}".ToLowerInvariant();
}
