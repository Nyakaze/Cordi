using System.Collections.Generic;
using System.Threading.Tasks;
using Cordi.Configuration;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxService
{
    private (int Version, bool Images) _formattedEmotes;

    public int EmoteFormat { get; private set; }

    public void SyncTwitchEmotes()
    {
        var current = (TwitchEmotes.Version, Config.ImageCacheEnabled);
        if (current == _formattedEmotes) return;

        _formattedEmotes = current;
        EmoteFormat++;
        RefreshFormatting();
    }

    public void ApplyTwitchEmoteSettings()
    {
        TwitchEmotes.Rebuild();
        _ = TwitchEmotes.RefreshAsync();
    }

    public async Task<string?> AddTwitchChannelAsync(string nameOrId)
    {
        var problem = await TwitchEmotes.AddChannelAsync(nameOrId).ConfigureAwait(false);
        if (problem == null) _config.Save();

        return problem;
    }

    public void RemoveTwitchChannel(TwitchEmoteChannel channel)
    {
        TwitchEmotes.RemoveChannel(channel);
        _config.Save();
    }

    public void ShowEmoteAsText(string name)
    {
        if (!Config.TwitchEmotes.TextNames.Contains(name)) SaveTextNames([.. Config.TwitchEmotes.TextNames, name]);
    }

    public void ResetTextEmotes() => SaveTextNames([]);

    private void SaveTextNames(List<string> names)
    {
        Config.TwitchEmotes.TextNames = names;
        _config.Save();
        TwitchEmotes.Rebuild();
    }
}
