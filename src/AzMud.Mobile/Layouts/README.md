# Built-in layouts

Layouts compiled into the touch app (see `AzMud.Mobile.csproj`, "Built-in layouts"). They use the desktop app's layout
format (`AzMud.App/Docking/LayoutState.cs`), so a layout saved by the desktop or the app can be dropped in here.

## layout.phone.json

The phone's starting layout. JSON has no comments, so here is what each part does on a phone:

| Part | On the phone |
|---|---|
| `tools` docked `top` with `window:vitals` | **Pinned above the output**: the Vitals bar stays in view on the Output tab. Any pane put in a top-aligned dock is pinned this way. |
| `documents` with `output` | The **Output** tab: the game text, the command line and the movement pad. |
| `statuswindow` | The **Affects** panel the shield button in the header opens. |
| `window:cap`, `gains`, `clan`, `Kingdom`, `OCLAN`, `gossip`, `OOC` | The **Chat** tab's filters, in this order. Windows the scripts capture to that are not listed here are added after them. |

How it is used:

- **DSLMUD** (the preset session) is given it as `layout.phone.json` in its session folder when the session is first
  created (or reset).
- **Any other session** on a phone uses it when it has no `layout.phone.json`, no desktop `layout.json` and no saved
  phone default (`layouts/default.phone.json`).

Changes made on the phone are saved in the session's own `layout.phone.json`; this file is only where it starts.
