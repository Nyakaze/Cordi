using System;
using Cordi.Configuration;

namespace Cordi.Services.Chatbox;

public sealed partial class ChatboxService
{
    public const int MaxRecentEmojis = 128;

    public void ToggleFavoriteEmoji(string token)
    {
        if (!Config.FavoriteEmojis.Remove(token)) Config.FavoriteEmojis.Add(token);

        _config.Save();
    }

    public void PushRecentEmoji(string token)
    {
        Config.RecentEmojis.Remove(token);
        Config.RecentEmojis.Insert(0, token);

        var limit = Math.Clamp(Config.EmojiPickerRecentLimit, 0, MaxRecentEmojis);
        while (Config.RecentEmojis.Count > limit) Config.RecentEmojis.RemoveAt(Config.RecentEmojis.Count - 1);

        _config.Save();
    }

    public bool IsFavoriteGif(GiphyGif gif) =>
        Config.FavoriteGifs.Exists(favorite => string.Equals(favorite.Id, gif.Id, StringComparison.Ordinal));

    public void ToggleFavoriteGif(GiphyGif gif)
    {
        var removed = Config.FavoriteGifs.RemoveAll(favorite => string.Equals(favorite.Id, gif.Id, StringComparison.Ordinal));

        if (removed == 0)
        {
            Config.FavoriteGifs.Insert(0, new GiphyGif
            {
                Id = gif.Id,
                Title = gif.Title,
                PreviewUrl = gif.PreviewUrl,
                Aspect = gif.Aspect,
            });
        }

        _config.Save();
    }
}
