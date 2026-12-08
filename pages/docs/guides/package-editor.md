# The package editor

The package editor is where you create, change and organise your settings. It is modelled on cMUD's Package Editor, so
if you know that one you already know where things are.

## Open it

Any of these opens the editor on the active session:

- **View › All Settings** (++cmd+shift+e++ on macOS, ++ctrl+shift+e++ on Windows and Linux).
- The main toolbar buttons **Aliases**, **Variables**, **Paths**, **Triggers**, **Macros** and **Buttons**, which open
  the editor already filtered to that kind.
- The command [[#EDITOR]].
- **Open in Editor**, or a double-click on a problem, in **Tools › Check Scripts…**.

The first time, the editor opens in a window of its own. It is a panel like the map: you can dock it into the session
window, tab it with other panels, float it again, or hide it on an edge. Where you put it is saved with the session's
layout. Closing the editor keeps it, so it opens again at once. See [the interface](../getting-started/interface.md) for
how panels dock.

![The package editor with a trigger selected](../images/shots/package-editor.png){ .shot }

*The tree of classes and settings on the left, the selected trigger on the right.*

## The tree

The tree shows your settings as classes (folders) and the settings inside them. Every row has the icon and colour of its
kind, a check box that switches it on or off, and a short detail: a script preview, or a variable's value.

- A disabled setting, and everything in a disabled class, is greyed.
- A dot marks a setting with unsaved changes.
- Click ▸ or double-click a class to open it. The arrow keys, ++enter++, ++plus++ and ++minus++ also work, and
  <kbd>*</kbd> opens everything inside.
- Drag a setting onto a class to move it there. Hold ++shift++ (or ++alt++) while you drop to copy it instead.
- Select several rows with ++cmd++ (++ctrl++ on Windows and Linux) -click, or a range with ++shift++-click. **Delete**,
  **Copy to…**, **Move to…** and dragging then work on all of them at once, and each is one **Undo** step. The form on
  the right shows the row you clicked last. A class selected together with settings inside it counts as the class alone.
- Right-click a row for **Enabled**, **Open in new tab**, **Show only this Class**, **Cut**, **Copy**, **Paste**,
  **Delete Setting**, **Copy to…**, **Move to…**, **Export Selection to XML** and **Execute script**.

Hidden classes are left out unless you tick **Show hidden**.

### Filter by kind

The icons down the left edge filter the tree. **All** shows everything, a kind's icon shows only that kind, and
++cmd++-click (++ctrl++-click elsewhere) combines kinds. The first icon turns the class folders on and off: off, you get
a flat list. In the editor, ++f3++ to ++f11++ do the same (classes, all, aliases, variables, paths, triggers, macros,
buttons, menus).

The **(root)** box above the tree roots it at one class. That is handy in a big package.

### Search

Type in the search box (++cmd+f++) to filter the tree by name, pattern, script and value. Tick **Names** to match only
names (for a trigger, its pattern; for a macro, its key). The box shows "2 of 5"; ++enter++ and ++shift+enter++ go to the
next and previous match, and ++esc++ clears the search.

## Make a setting

Choose **New ▾** (++cmd+n++ or ++ctrl+n++) and pick a kind: Alias, Trigger, Variable, Macro (key), Button, Event handler,
Function, Alarm, Path and so on, or **Class folder** for a folder. **Edit › New** in the editor's menu has every kind. The new setting goes into the class that is selected. Fill in the form on the right;
the header shows what you are editing (`Alias: eb`), its class path, and whether it has unsaved changes.

Every kind has a **Name** (or pattern, key and so on) row, a **Language** box (zScript or Lua), and a **Script Text** tab
with the commands to run. Below the form, the **More** button (at the left of the tabs)
opens an options panel with the kind's options, a
**Priority**, **Notes** and **Not saved** (keeps the setting out of the saved file). Each kind has its own guide:
[aliases](aliases.md), [triggers](triggers.md), [macros](macros.md), [variables](variables.md), [events](events.md),
[buttons](buttons.md), [paths](paths.md) and [alarms](timers.md).

You can also make settings by script (`#ALIAS`, `#TRIGGER`, `#VARIABLE`, `#KEY`...). They appear in the tree as soon as
they run, and the editor keeps up with changes made by scripts while it is open.

### Switch settings on and off

Tick or clear the check box on a row, or use **Edit › Enabled**. A disabled trigger never fires; a disabled class
disables everything inside it, and a class can run scripts when it is switched on or off (**Script when the class is
enabled** and **Script when the class is disabled**). The command [[#CLASS]] does the same from a script, and [[#T+]] and
[[#T-]] switch triggers and classes.

## Classes, packages and modules

A **class** is a folder. Put the aliases, triggers and variables for one job, such as healing or chat, in one class and
you can switch the whole job off at once. Classes nest.

A **package** is a file of settings you can load into more than one session. The tabs above the tree are **All**, your
session's own settings, and one tab for every loaded package. Packages are made of **modules**; a package made in azMUD
has one module with its own name.

| Button | What it does |
|---|---|
| **Load Package…** | Copies a package file into the shared library, loads it in this session and adds it to the session's list. |
| **New Package…** | Starts an empty package in the library, loaded in this session. |
| **Library ▾** | Lists the packages in the library, to load one. |
| **Unload** | Removes the package from this session (the same as [[#UNLOAD]]). |
| **▲ / ▼** | Moves the package in the session's list. Packages load in that order, and a setting of the same name in an earlier module wins. |
| **Export…** | Writes the selected class, or the tab's settings, as a cMUD `.pkg`, cMUD XML or azMUD `.json`. |

A loaded package is shared: saving writes your edits back to the package, and other sessions get them the next time they
load it. The first time azMUD overwrites a package file in a run, it copies the old file beside it as `<name>_bak<ext>`
(with a date if a backup already exists).

**Edit › Package Properties…** edits the package's name, version and description. Packages from cMUD's default list are
hidden; **View › Show default packages** shows them.

## Save and revert

Nothing you change reaches your live settings until you save. The first edit to a setting makes a private draft; the
toolbar's **Save changes** (++cmd+s++ or ++ctrl+s++) applies every draft, adds and removes the settings you added and deleted, and saves
the session. **Revert** throws every draft away.

- Closing the editor with unsaved changes asks **Save**, **Discard** or **Cancel**. So does closing the session tab and
  quitting.
- **Undo** and **Redo** (++cmd+z++ and ++cmd+shift+z++, or ++ctrl++ on Windows and Linux) step back through unsaved edits only, up to 200 steps. Saving clears them.
- If a script changes a setting you are editing, the header shows a notice with **Reload** and **Keep mine**. Saving
  after **Keep mine** overwrites the script's change.

Separately from the editor, azMUD saves the session in the background a couple of seconds after a script changes
anything (a variable, say), so a crash loses very little.

## The script box

Scripts are written in the **Script Text** tab, an editor with highlighting, line numbers and folding for `{}` blocks.

- Type `#` for commands, `%` for functions and predefined variables, `@` for your variables and `$` for locals and named
  parameters. Press ++ctrl+space++ to open the list anywhere, and ++enter++ or ++tab++ to insert.
- A line under the box shows the syntax of the function or command at the caret.
- Hover over a name that is one of your settings to see its value or script. ++cmd++-click it (or ++f12++) to open it;
  **Back** and **Forward** (++cmd+left-bracket++, ++cmd+right-bracket++) walk the history.
- ++f1++ opens the reference for the command under the caret.
- **Editor › Check syntax** (++cmd+k++ or ++ctrl+k++) checks the selected setting's scripts and patterns, drafts included, and puts the
  caret on the first problem. **Editor › Reformat script** lays a script out as indented lines.
- **Editor › Execute script** runs the script as it is now in the session, without saving.

## The other tabs

Besides **Script Text**, the tabs under the form (++cmd+1++ and up select them) are:

- **Pattern**, **Wizard** and **Test Pattern** for triggers: see [triggers](triggers.md).
- **Compiled Code** (shown with **View › Show advanced tabs**): how azMUD understood the script, with every error and warning and its line, and for a trigger the
  regular expression its pattern became.
- **XML** (also with **View › Show advanced tabs**): the setting as cMUD XML.

### The XML view

The **XML** tab shows the selected setting as cMUD XML. Edit it and choose **Apply XML**, or just save: the XML is read
back into the draft. If the XML is not a valid setting of that kind, the tab shows the error and saving stops until you
fix it. A class shows its contents too, read only.

Use it to copy a setting to someone else, to fix a field the form does not show, or to see exactly what an export will
write. Copying a row (++cmd+c++ with the tree focused) also puts its XML on the clipboard, and pasting adds the XML as
new settings. **Edit › Export Selection to XML…** and **File › Import XML…** work on files.

## Check everything at once

**Tools › Check Scripts…** (also **File › Compatibility Report** in the editor's menu) parses every script and pattern in
the session and its packages and lists errors, warnings and zMUD-only syntax. A double-click opens the setting with the
caret on the problem. It is the first thing to run after importing settings from zMUD.

## Make settings from the game

You do not have to open the editor to start a setting. Right-click a line in the output and choose **Create Trigger from
Selection…** or **Create Alias from Selection…**: the editor opens on a new, unsaved setting with the line already in
place. **Actions › Make Trigger…**, **Make Alias…**, **Define Macro Key…**, **Make Button…** and **Record Path** start other
settings from the menu bar.
