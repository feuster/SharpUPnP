# Style guide

The web page of the media server and the windows of the player, the controller and the launcher look alike:

- colour themes: `apps/Shared/Themes.cs`, for the web page and the windows
- shapes, web page: `apps/Upnp.App.MediaServer/web/app.css`
- shapes, windows: `apps/Shared/Theme.axaml` and `ThemeWindows.cs`
- texts: French and Spanish run about a third longer than English; let a text wrap or a row break, do not cut it
  (translations in `apps/Shared/lang`)

## Colours

A theme is one line in `Themes.All`: an id, a name, whether it builds on the dark or the light look, and ten colours.
The settings of the windows and of the web page list what is there. A test holds text to at least 4.5:1 against
ground, surface and accent. *As the system* (the default) switches between `light` and `dark`. The windows share one
choice (`theme.txt` in the user's application data; open windows of other programs follow at their next start); the web
page keeps its own per browser. The black video area, and what stands on it, stays dark in every theme.

`Blue`, `Red` and `Green` are dark themes after the palettes Glacier Blue, Ruby Red and Olive Luxe; their
values are in `Themes.cs`. They come on top of light and dark, which stay as they were. The two the system switches between:

| Role | Light | Dark | CSS | XAML |
|---|---|---|---|---|
| Ground (page, window) | `#EEF1F4` | `#10161D` | `--ground` | `GroundBrush` |
| Surface (bars, buttons, dialogs) | `#FFFFFF` | `#1A232D` | `--surface` | `SurfaceBrush` |
| Text | `#14202B` | `#E6EDF3` | `--ink` | `InkBrush` |
| Secondary text | `#52616F` | `#9FB0BF` | `--muted` | `MutedBrush` |
| Lines and borders | `#D5DCE3` | `#2C3946` | `--line` | `LineBrush` |
| Accent, links, focus | `#1F5F99` | `#7DB8EE` | `--accent` | `RingBrush`, Fluent accent |
| Text on the accent | `#FFFFFF` | `#10161D` | `--ground` | `AccentButtonForeground` |
| Error | `#B3261E` | `#FF8A65` | (none yet) | `ErrorBrush` |

Video, music and picture are shown on black in every theme.

## Glass

Each theme has a second form, `<id>-glass`, derived from it in `Themes.All`: the same colours with soft light behind
them and highlights. The values (opacity, glow, sheen) are in `Themes.cs`; tests hold text on them to 4.5:1.
*As the system* stays plain.

- Web page: only the header and the bar of what plays are translucent and blurred; dialogs, buttons and tiles get a
  highlight. On those two bars links are in the text colour, as the accent would be too faint over what scrolls below.
  Without `backdrop-filter`, or with reduced transparency asked for, the bars are opaque.
- Windows: gradients in opaque colours, no see-through to the desktop; drop-downs and flyouts are plain.

## Kinds of content

A tile has the colour of its kind and a white line icon. The colour is never the only sign: the icon and the shape
differ too, and the windows give the kind to screen readers.

A station's or channel's logo is shown whole on a white tile in every theme: many are dark on a transparent ground.

| Kind | Colour | Shape on the web page |
|---|---|---|
| Audio | `#5B3FA8` | square, like a record sleeve |
| Video | `#0D6470` | 4:3, rounded |
| Image | `#9A4A14` | 4:3, rounded |
| Folder | the theme's; `#3D5A80` in light and dark | with a tab |
| File | `#52616F` | 4:3, rounded |
| One folder up | the theme's; `#52616F` in light and dark | arrow up |

## Type

- Text: Segoe UI Variable, Segoe UI, then the system's. 16 px on the web page, line height 1.45.
- Headings and titles of what plays: Bahnschrift (DIN Alternate elsewhere), semibold; 20 px in the windows.
- Secondary text and times: smaller (0.85 to 0.9 rem) or in the secondary colour; times with figures of one width.

## Buttons and fields

- Buttons, the search field and the selections of the windows are pills with a 1 px border on the surface colour; in
  the windows they are at least 36 px high. Selections on the web page have 8 px corners.
- Checkboxes, sliders and progress bars are drawn in the accent.
- One primary action per group (Play, View, Save) is filled with the accent.
- Hover colours the border. A pressed or switched-on button is filled with the accent.
- A disabled button is faded (40 to 45 %), not greyed.
- An action has a text label. Only previous and next are icons, with an accessible name and a tooltip.

## Focus

- A 3 px ring in the accent colour, outside the control: offset 2 px on the web page, margin 5 px in the windows.
- Keep 10 px or more between neighbours and 8 px to the edge of a container, so that no ring is cut off.
- Inside lists the ring lies on the inner side, because lists clip.
- Everything works with the keyboard; what is hidden is not focusable.

## Spacing and corners

- Steps of 4 px: 8 inside a group, 12 between controls and around bars.
- Corners: tiles 11 px (0.7 rem), list entries 8 px, dialogs 13 px, pills fully round.
- A bar at the bottom (what plays) has a 3 px line in the audio colour on top.

## Full screen and overlays

- The picture keeps the whole screen; controls lie over it at the bottom.
- On phones and touch screens the web page plays with its own control bar, never with a slider beside the browser's:
  44 px high targets, the volume named. A broadcast has no position bar.
- A slideshow on the web page fades each new picture in over 0.8 s, not where reduced motion is asked for. The player
  changes pictures without a transition.
- They come with a click or a key and go two seconds after the last action (2 to 30 as set), not while a list of theirs is open.
- The chapter bar lies in one row above the other controls and scrolls sideways: tiles of a picture (16:9, black
  behind) and time with title, the current one with an edge in the accent colour. Where there is no room (40 rem wide or
  32 rem high, 640 × 512 in the player) a button *Chapters* brings it; it is closed at first.
- The visualizer draws 16 bands on black in both looks: hue from blue (deep) to red (high), older rows darker, at most
  30 pictures a second; bars fall 1.6 of the height a second, peaks wait 0.5 s. A slow computer gets 10 by 10 wider
  bars. The banner below is of the theme's surface colour and stays in full screen; in the page it holds the controls of
  the music bar, which is hidden meanwhile. It turns slowly, not where reduced motion is asked for; nothing flashes.
- The chapter bar has an arrow at each end when not all tiles fit, disabled at its end.
- In the page's control bar, speed, picture-in-picture and play on a device stand before *Full screen* and wrap with the
  rest; there is no overflow menu. What the browser cannot do is not shown.
- Subtitles are off until chosen. The web page draws them white on 75 % black, above the controls; in full screen their
  size is 5 % of the screen's height (at most 3.5 % of its width).

## Messages

Errors stand next to what caused them, in words, and are announced (`aria-live`, `LiveSetting="Polite"`). An empty
list says why it is empty.
