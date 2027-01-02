# RimCoop

[Русский](README.md) · [Get help or suggest a feature](https://github.com/iamakhnach/RimCoop/issues/new/choose)

![Two players sharing a RimWorld colony](RimCoop/docs/art/cover.png)

**Run one RimWorld 1.7 colony together.** While a friend holds the entrance, you can get the wounded to the hospital. Each player has their own camera. Everyone shares the same colonists, supplies and decisions.

## Choose your mods

| How you play | What to install |
| --- | --- |
| Co-op with the base game and optional DLC | [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077) and [RimCoop](https://steamcommunity.com/sharedfiles/filedetails/?id=3867942622) |
| Co-op with other mods | Add [RimCoop Connector](https://steamcommunity.com/sharedfiles/filedetails/?id=3854182247). Its version must match RimCoop. Some mods have limited support. |
| Single player with the redesigned Mods menu | [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077) and [Mod Window Redux](https://steamcommunity.com/sharedfiles/filedetails/?id=3857541233), which also redesigns the console. RimCoop already includes both. |
| Just the minimap and the tile map preview, without co-op | Harmony and [Minimap & Map Preview](MinimapAndPreview/README.md), not yet tested in game |

Subscribe on Steam Workshop. If a page is unavailable, ask the host for a ready-to-play copy. **GitHub’s “Download ZIP” does not include the compiled mods.** For manual installation, put each complete mod folder in RimWorld’s Mods folder. Remove older copies before updating. Keep only one copy of each mod.

## Start a session

1. **Everyone** opens Mods. For your first game, load Harmony → Core → active DLC → RimCoop. Put Connector immediately after RimCoop if needed. Disable other multiplayer mods and restart RimWorld.
2. Match your game build, language, active DLC, mod versions, load order and settings. Try a new colony first. Back up any existing save before hosting it.
3. **Host** — select **Co-op → Host a game → Open lobby**. Start a new colony or load a save.
4. **Guests** — accept a Steam invitation or select **Co-op → Join a friend** from the main menu and choose the host. The colony loads automatically.

**Joining by address** — the host enables direct connections and selects **Copy invitation**. Send it privately. Guests copy the message and select **Co-op → Join a friend → Paste invitation → Join**. Use a trusted LAN or VPN. A direct connection does not verify the host’s identity. No shared network or public IP? See the experimental [RimCoop Link](RimCoopLink/README.md), not yet tested in game.

Press **Enter** to chat, **Alt + left-click** to mark a spot, or click a player’s name to see where they are looking. The host sets guest permissions and saves the colony.

## Troubleshooting

- **Can’t find a friend?** Check that the lobby is open and the host allows Steam connections. Ask for a direct Steam invitation if the lobby is invite-only.
- **Joining by address fails?** Use a fresh invitation and check the port (default 30503). **Check connection** tests reachability only. Double-check the room code and mod list.
- **Different mods or settings?** Review the changes before choosing **Match the host and restart**. This can change your language, enabled mods and settings. Copy local mods manually. Check custom settings saved separately by other mods.
- **The game pauses when someone joins?** Wait for the colony to reload. If players keep falling out of sync, test a new colony with only Harmony, RimCoop and matching DLC. Keep your original save intact.
- **A mod action is unavailable?** Check guest permissions and try the same action as host. Test extra mods in small groups on a separate colony. Keep any required dependencies enabled.

RimCoop is experimental. Windows, groups of three or more and gravship landings have had limited testing. Steam Deck is currently unsupported.

[Report a problem or suggest an improvement](https://github.com/iamakhnach/RimCoop/issues/new/choose). Include what happened and whether you were hosting or joining. Remove addresses, room codes, invitations and personal details from anything you share.

**Logs:** press **Open log folder** in the RimCoop settings and attach the newest `RimCoop *.log` from the host and the guest. It includes the mod list. On a Mac the folder is `~/Library/Application Support/RimWorld/RimCoop/Logs`. If the game crashes, also attach `Player.log` from `~/Library/Application Support/Ludeon Studios/RimWorld by Ludeon Studios/Logs`.

## License

You may modify RimCoop and publish mods based on it if you visibly credit the author: “Based on RimCoop by STICKEERS” with a link to this repository. The rights to the original stay with STICKEERS. See [LICENSE](LICENSE).
