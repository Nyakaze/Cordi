## [test-version-v3](https://github.com/Nyakaze/Cordi/compare/test-version-v2.2...test-version-v3) (24-12-2026)

### Notifications
 - **Added:** Notifications page: choose which popups you want (Discord connection, messages that failed to send, translation problems, Cordi updates and more), where they appear and when they stay quiet. All popups start off. -> Notifications
 - **Changed:** Popups have a new look, pause while you hover them, can be closed with the ✕, and repeats can be merged or stacked. -> Notifications

### General
 - **Added:** Guided Discord setup: paste your bot token, click Connect, and Cordi sets up the rest and sends a test message. An existing setup is never overwritten. -> Settings -> Discord
 - **Added:** A What's new window opens once after an update. Open it any time with the document button in the sidebar.
 - **Added:** A mapping without a Discord channel has a + button that creates one for you. -> Chats -> Channel Mappings
 - **Added:** Picking a settings search result scrolls to that setting and highlights it, and sidebar sections can be collapsed by clicking their heading.
 - **Added:** Click Messages, Peers or Emotes at the top of the settings window to see your stats for today and the last 14 days.
 - **Changed:** Settings, menus and popups have a cleaner look with less rounded corners, and the settings window, sliders and text fields no longer stutter.
 - **Changed:** Lodestone portraits are kept across restarts.
 - **Fixed:** Sidebar icons overlapping their labels at larger font sizes, a wrong portrait after a name change, and custom avatars needing a restart to update.
 - **Fixed:** Messages could reach Discord twice or out of order, go missing after a reconnect, or stop for two hours when a webhook was deleted.
 - **Fixed:** Auto-translate brackets, HQ and boxed numbers turned into stray characters on Discord.
 - **Fixed:** A damaged settings file stopped Cordi from loading. Cordi now starts with defaults and keeps the old file.
 - **Fixed:** Slash commands work right after you turn them on. -> Slash Commands
 - **Fixed:** Turning Cordi off could freeze the game for a few seconds.

### Activity
 - **Added:** Discord Rich Presence: show your character, free company, world, party, zone and job on your Discord profile, with your own text and switches to hide your name, world or location. Off by default. -> Activity -> Rich Presence
 - **Added:** `{party}` placeholder for games, showing the party size like "(2 of 5)". -> Activity -> Playing
 - **Added:** Emote rules can answer with an emote of your own, like Blown Away when someone slaps you. -> Activity -> Emotes -> rule -> React with
 - **Fixed:** When Discord shows the same game twice, the entry with more details is used.

### Party Radar
 - **Added:** Optional popups when someone joins or leaves your party and when it's full. -> Notifications
 - **Fixed:** Shortened raid names like "Anabaseios: The Twelfth Circle" no longer start with a colon.
 - **Fixed:** Logging in, reloading or turning Party Radar on while in a party posted "joined" for everyone.

### Peeper
 - **Changed:** The right-click menu shows the player's name and world, opens their FFLogs or Tomestone page, and blacklisting also adds them to the game's blacklist.
 - **Fixed:** Blacklisted players set to "Any world" or typed in different capitals still triggered alerts. -> Watchers -> Blacklist

### Emote Log
 - **Fixed:** Right-clicking an entry could target a different player with the same name.
 - **Fixed:** Repeated emotes from blacklisted players were still posted to Discord.
 - **Fixed:** Repeats of the same emote by the same player were counted only once in the emote totals.

### ChatBox
 - **Added:** Discord formatting like bold, spoilers, quotes and lists in messages and while typing, with a toolbar on selected text and Ctrl+B/I/U. -> ChatBox -> Content
 - **Added:** Click an image to see it full size in game, copy it or save it.
 - **Added:** Each channel keeps its own unsent text, reply and images, and the text survives a restart. -> ChatBox -> Overview -> Input
 - **Added:** Text Size setting, and the length bar shows how many messages a long text will be split into. -> ChatBox -> Appearance
 - **Added:** Right-click an item for Universalis prices and Garland Tools, or a player for Lodestone, FFLogs, Tomestone and the game's blacklist.
 - **Added:** Your name and mention keywords can count as a mention without an @ in front. -> ChatBox -> Mentions -> Detection
 - **Added:** BTTV and 7TV emotes: names like monkaS show as images, and you can add the emotes of up to 10 Twitch channels. In game, only Cordi users see the image. -> ChatBox -> Content -> Twitch Emotes
 - **Added:** Cordi offers to import your tell history from XIV Messenger and turn it off, if it's running and you haven't imported before.
 - **Changed:** Message popups are chosen per channel, with one switch for direct messages, and also work in muted channels. The switches moved there from Mentions. -> Notifications
 - **Changed:** Right-click menus match Cordi's look, links are drawn as tinted chips, and people without a portrait show initials.
 - **Changed:** The Game Chats picker is easier to read and shows when a chat type already lands in another channel. -> ChatBox -> Channels
 - **Changed:** Deleting a channel, its history, a person or all messages asks first.
 - **Fixed:** Pasting images, big searches and clearing storage could freeze the game.
 - **Fixed:** A disabled channel kept collecting messages. -> ChatBox -> Channels
 - **Fixed:** If the game crashed while ChatBox muted its chat sounds, they stayed off.
 - **Fixed:** The first part of a long reply lost its end.
 - **Fixed:** Auto-translated messages could be sent late or get lost, clicking Translate could do nothing, and DeepL and the LLM ignored the language you picked to translate from.
 - **Fixed:** Links in chat could make Cordi load huge images or reach addresses on your own network.
 - **Fixed:** Replies to a Party Finder tell from another world were rejected.
 - **Fixed:** A tell the game rejects shows the reason and puts your text back in the input.
 - **Fixed:** The game's reply key (Alt+R) opens Cordi's direct message window or ChatBox instead of the game's own input.
 - **Fixed:** XIV Messenger import: some logs were missed, some tells were imported twice, and "Load older" stopped at imported messages.

## [test-version-v2.2](https://github.com/Nyakaze/Cordi/compare/test-version-v1...test-version-v2.2) (11-11-2026)

### Activity
 - **Added:** Custom presets can be global or tied to a single character.
 - **Added:** Import titles from Honorific, choosing to keep them per character or make them global. -> Activity -> Custom

### Emote Log
 - **Fixed:** Custom `/em` emotes aimed at you now show in the Emote Log window and on Discord, without an emote-back button or reaction.

### ChatBox
 - **Added:** Channels can be bound to an ExtraChat channel; its messages land there and messages sent from it go out through ExtraChat. -> ChatBox -> Channels -> ExtraChat
 - **Added:** Each Linkshell and Cross-world Linkshell has its own colour. -> ChatBox -> Appearance -> Chat Colours
 - **Fixed:** Avatar Size now applies to every message instead of only those with jumbo emoji.
 - **Fixed:** The hover toolbar on follow-up messages from the same person was squashed; it keeps its full size now.
 - **Fixed:** Arabic and Hebrew text showed as boxes; letters now render, join up and read right to left.
 - **Fixed:** Images posted in a mapped Discord channel showed as a dead link on Discord and sometimes in game; they are now re-posted as a real attachment before the original is removed.
 - **Added:** Send images from the ChatBox by pasting, dropping a file or using the attach button (can be hidden). Needs the chat to be mapped to a Discord channel. -> ChatBox -> Content -> Images
 - **Added:** A bar under the input shows how much of the message limit is used, counting emote and image links.
 - **Added:** Option to put the cursor in the GIF picker's search bar when it opens. -> ChatBox -> Content -> GIF Picker
 - **Fixed:** Messages between 450 and 480 characters, or made longer by emote links, were cut off instead of split.
 - **Removed:** "Click Through when unfocused", which never worked.


## [test-version-v2](https://github.com/Nyakaze/Cordi/compare/test-version-v1...test-version-v2) (11-11-2026)


## [test-version-v1](https://github.com/Nyakaze/Cordi/compare/test-chatbox-v5...test-version-v1) (17-10-2026)

### General
 - **Fixed:** Known characters were capped at 1000 and then re-looked-up on the Lodestone; all are kept now.
 - **Changed:** Known characters moved to their own file, keeping settings lean.
 - **Changed:** Player avatar/Lodestone lookups are now shared across Chatbox, Peeper, Emote Log, Party and Discord.
 - **Fixed:** Failed Discord deliveries from Peeper/Emote Log are now logged in the Log tab.

### Emote Log
 - **Added:** Configurable overlay entry limit, emote-back hold duration, and its own unhide-on-emote-back switch.
 - **Added:** Fully customizable overlay line with per-piece formatting and colour. -> Watchers -> Emote Log -> Overlay Display
 - **Fixed:** Broken test-button target id, Discord reaction freeze, overlay stutter, and wrong turn direction/dropped hold when emoting back repeatedly.

### Peeper
 - **Fixed:** Visibility plugin integration could freeze/crash the game; now uses the proper API.
 - **Added:** "Unhide players hidden by Visibility" setting with configurable stay-visible duration.
 - **Added:** Fully customizable overlay line, same as Emote Log. -> Watchers -> Peeper -> Overlay Display
 - **Fixed:** Manually hidden players stay hidden, unhidden players revert on their own, and the Visibility whitelist no longer gets polluted.
 - **Changed:** Renamed consistently to "Peeper" throughout settings (migrates automatically).

### Combined Overlay
 - **Added:** Own on/off switch, drag-to-corner layout (replacing left/right swap), in-page watcher status and toggles.
 - **Fixed:** Combined window alone no longer leaves both halves empty when "detect while closed" is off.

### ChatBox
 - **Added:** GIF picker (GIPHY search/trending, favourites, remembered searches), recent-DMs button with search, per-channel Server Rail colour, and ESC-clears-input toggle.
 - **Fixed:** Chat keybind focus after logout, and a duplicate scrollbar in Server Rail/Channel List.

### Activity
 - **Added:** Emote titles with custom rules and display duration, self-targeting for testing, and PatMe/PatMeHonorific import.

## [test-chatbox-v5](https://github.com/Nyakaze/Cordi/compare/test-chatbox-v4.2...test-chatbox-v5) (16-09-2026)

### ChatBox
 - **Added:** New "Global Read option" -> Chatbox -> Mentions -> Notifications
 - **Added:** Arrow up and down in the input walk through the messages you already sent, like the vanilla chat does. The last 50 are kept and shared between the chatbox and the conversation windows.
 - **Added:** New "Colour Messages by Channel" option. The message text takes the colour of its chat type like the game chat does, so a party message is party coloured. Party Icons colours stay on the name. -> Chatbox -> Appearance -> Messages -> Colour Messages by Channel
 - **Fixed:** "Send Tell" in the game's own right click menu now opens the conversation in Cordi instead of filling in the vanilla chat.
 - **Fixed:** Player name completion kept suggesting names after the target was already typed out. It now stops once the name is complete, and matching works across the whole name instead of one word at a time.
 - **Fixed:** Picking a command like /wave from the completion ran it but left the text in the input, so the next Enter ran it a second time. One Enter now completes, runs and clears it.
 - **Fixed:** Messages took up more room than their text needed. The emote size no longer stretches rows without emotes, the hover box now ends where the message ends, and the avatar never makes a row taller than the message. With Message Spacing and Line Spacing at 0 the lines now sit directly on top of each other. -> Chatbox -> Appearance -> Message Spacing / Line Spacing

### Advertisement Filter
 - **Fixed:** The pattern list could end up empty and never filled itself again. The default patterns are restored once on update. Patterns you added yourself stay, and nothing is added twice.

### Translation
 - **Changed:** The free service is now Bing + Google instead of the old Google endpoint that ran into rate limits. DeepL is the new default, and without an API key the free Bing and Google services answer.
 - **Added:** Chat noise filter. Things like "hahaha", "o7", "gg" or "lol" no longer cost a request. Clicking translate yourself still works. -> Chatbox -> Translation -> Scope -> Skip Chat Noise
 - **Added:** Local language detection through Lingua, with a confidence threshold and a per channel language memory, so short words are no longer mistaken for random languages. -> Chatbox -> Translation -> Languages -> Detection Confidence
 - **Changed:** Language detection is set to "Local first" once on update, so existing setups get the fewer requests as well. Switch it back to "Always online" and it stays that way. -> Chatbox -> Translation -> Languages -> Language Detection
 - **Added:** Option to skip relayed Discord messages. -> Chatbox -> Translation -> Scope -> Translate Discord Messages
 - **Fixed:** Manual translations are no longer silently dropped while a rate limit is active. They now skip the queue and report a failure if they really fail.
 - **Fixed:** The rate limit backoff decays again instead of staying high for the rest of the session.


## [test-chatbox-v4.2](https://github.com/Nyakaze/Cordi/compare/2.3.0...test-chatbox-v4.2) (14-09-2026)

### General
 - **NEW UI:** Completely reworked the UI of Cordi.
 - **Added:** ChatBox Feature
 - **Added:** ChatBox Messanger

### ChatBox
 - **Info:** As its the first automated release and I already said whats in there, im not gonna put all of it here again

## [2.3.0](https://github.com/Nyakaze/Cordi/compare/2.2.0...2.3.0) (26-05-2026)

### Player Track Tab
 - **REMOVED:** Completly removed

### Peeper
 - **Added:** Outer Glow for Peeper Text

### Activity
 - **Added:** Custom Activitys presets.
 - **Fixed:** A bug where Custom Activitys cleared sometimes.
 - **Fixed:** A bug where Custom Activitys where not clearing correctly.

### Discord Chat
 - **Updated:** More emote parsing

## [2.2.0](https://github.com/Nyakaze/Cordi/compare/2.0.5...2.2.0) (26-05-2026)

### Player Track Tab
 - **Added:** A new Tab called "Player Track".
 - **Added:** Option to track player changes like Name, World, Free Company, etc.

### Discord Activity
 - **Fixed:** A bug where Lightless thinks its a Link you want promote.

### Discord Chat
 - **Added:** Emote Parsing. Emotes will now be shown in Game when sent through Discord.

## [2.1.2](https://github.com/Nyakaze/Cordi/compare/2.0.4...2.0.5) (29-04-2026)

### General
 - **UPDATE:** API15 Update

## [2.0.5](https://github.com/Nyakaze/Cordi/compare/2.0.4...2.0.5) (25-04-2026)

### Slash Commands
 -**Added:** All Emotes beeing avaiable through Discord Commands.
 -**Added:** Custom Commands which will be executed ingame when called through Discord.
 -**Added:** Option to enable/disable Custom Commands and Groups through Discord.

### Activitys
 - **Fixed:** Some bugs where prioritys were set wrong and blacklisting not working.
 - **Added:** Placeholder for small and large image Texts.

### Peeper
 - **Fixed:** A bug where the context menu text had the wrong color.

## [2.0.4](https://github.com/Nyakaze/Cordi/compare/2.0.2...2.0.4) (16-04-2026)

### Activitys
 - **Updated:** Time related placeholders now update title correctly
 - **Changed:** Recognition of Activitys to be more accurate.

### Log Tab
 - **Added:** Log Tab to see Plugin Logs. Visible when pressed Ctrl + Shift + L while Cordi window is selected.

## [2.0.2](https://github.com/Nyakaze/Cordi/compare/2.0.1...2.0.2) (14-03-2026)

### General
 - **Fixed:** A bug where the targetdot had a fixed offset. Not scaling with characters size

## [2.0.1](https://github.com/Nyakaze/Cordi/compare/2.0.0...2.0.1) (14-03-2026)

### Windows
 - **Updated:** Windows can now be resized without a size restriction.

### Chats
 - **Fixed:** A bug where the Chat Mappings were not working.

## [2.0.0](https://github.com/Nyakaze/Cordi/compare/1.2.1...2.0.0) (14-03-2026)

### Overhaul
 - **Overhauled** the entire Config Window.

### Chats
 - **Added:** A new Tab called "Chats" to the Config Window.

### Peeper
 - **Added:** Options for Transparency
 - **Added:** Option for Direction Arrow
 - **Added:** Option for Distance
 - **Added:** Option for Showing Peepers Target
 - **Added:** Option for Change highlight color
 - **Added:** Option for Target Dot
 - **Added:** Option for Hide Titlebar

### Emote Log
 - **Added:** Options for Transparency
 - **Added:** Option for Hide Titlebar

### Combined Window
 - **Added:** A new Tab called "Combined" to the Config Window.

### Activitys
 - **Added:** Option for Gradient Titles
 - **Added:** Option to Blacklist certain Activitys

### Settings
 - **Added:** Option to change the fontsize

## [1.2.1](https://github.com/Nyakaze/Cordi/compare/1.2.0...1.2.1) (11-02-2026)

### Party
 - **Fixed:** A bug where Cross Realm Parties were not working in Party Track Feature.
 - **Added:** A Summary of the Party when the Party fills.

## [1.2.0](https://github.com/Nyakaze/Cordi/compare/1.1.6...1.2.0) (09-02-2026)

### Remember Me
 - **Fixed:** Item Icons not showing up in the Examine Tab.
 - **Updated:** Examine Glamour window to look nicer.
 - **Added:** Colors for Glamour Slots
 - **Added:** Try On feature
### Peeper
 - **Added:** Better default sound when a player is peeping.
 - **Added:** Option to disable Notifications in Combat.
 - **Added:** Option to disable Sounds in Combat.
 - **Fixed:** A bug where the Discord Notification didnt update if the peeper looked away to fast.
### Chats
 - **Added:** Option to get notified in a different Channel when u get a tell.
### Party
 - **Fixed:** A bug where an Error was thrown, when a player had no Logs.



## [1.1.6](https://github.com/Nyakaze/Cordi/compare/1.1.5...1.1.6) (08-02-2026)

### Chat
 - **Added:** ExtraChat Plugin Support.

## [1.1.5](https://github.com/Nyakaze/Cordi/compare/1.1.4...1.1.5) (08-02-2026)

### Discord
 - **Fixed:** Reactions sometimes failing.
### General
 - **Fixed:** A lot of under the hood changes.
### UI
 - **Added:** "WIP" Text to Examine Feature.
 - **Updated:** View of Remembered and Examined People.

## [1.1.4](https://github.com/Nyakaze/Cordi/compare/1.1.3...1.1.4) (07-02-2026)

### General
 - **Added:** Experimental Warning for Discord Commands.
 - **Added:** Tooltip for Chat Mappings.
 - **Added:** Stats to the Config Window.
 - **Fixed:** Tooltips not beeing in the top right corner.
 - **Updated:** Discord Bot Button to be disabled when the bot is starting or stopping.
 - **Changed:** Cordi Peep window to Peeper window.
 - **Changed:** Discord Bot Token input to hide the token.


## [1.1.3](https://github.com/Nyakaze/Cordi/compare/1.1.2...1.1.3) (06-02-2026)

### Webhook Service
 - **Fixed:** Webhooks sometimes throwing Errors. Should now reliably send messages.
