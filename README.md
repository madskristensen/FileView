[marketplace]: <https://marketplace.visualstudio.com/items?itemName=MadsKristensen.FileView>
[vsixgallery]: <https://www.vsixgallery.com/extension/FileView.8401996c-040d-495b-9353-bf3074e92189>
[repo]: <https://github.com/madskristensen/FileView>

# File View for Visual Studio

[![Build](https://github.com/madskristensen/FileView/actions/workflows/build.yaml/badge.svg)](https://github.com/madskristensen/FileView/actions/workflows/build.yaml)
[![Install from VSIX Gallery](https://www.vsixgallery.com/badge/FileView.8401996c-040d-495b-9353-bf3074e92189.png)][vsixgallery]
[![GitHub Sponsors](https://img.shields.io/github/sponsors/madskristensen)](https://github.com/sponsors/madskristensen)

Download this extension from the [Visual Studio Marketplace][marketplace]
or get the latest CI build from [Open VSIX Gallery][vsixgallery].

----------------------------------------------

**Browse the real file system next to Solution Explorer.** File View is a
tool window that shows a tree of files and folders for your open solution -
or the containing Git repository when one exists.

## Open File View

Use **View > File View**. The window does not auto-open. When you show it
with a solution already loaded, it resolves the root and loads the tree.

## Smart root folder

1. Locate the open solution (`.sln`, `.slnx`, or `.slnf`).
2. Walk up for a `.git` folder or file.
3. Prefer the Git root when found; otherwise use the solution folder.

## Solution Explorer-style tree

- Lazy-loaded folders (children load on expand)
- Icons from Visual Studio (`IVsImageService2`) plus special monikers for
  known folders such as `.git`, `.vs`, `.github`, and `node_modules`
- Native tool-window search
- VS theming so the tree matches Light, Dark, and Blue themes

## Toolbar

| Command | Action |
| ------- | ------ |
| Refresh | Reload the tree from disk |
| Add Folder | Add another root folder from anywhere on disk |

## Extra roots and `.folders.json`

Use **Add Folder** to pin additional directories into the tree. Paths are
saved relative to the primary root in `.folders.json` at that root:

```json
{
  "folders": [
    "../shared",
    "D:/tools/scripts"
  ]
}
```

If the file is missing, File View still shows the solution or Git root.
Additional roots can be removed from the tree via the context menu without
deleting them from disk.

## Context menu

Right-click files and folders for common actions:

- Open
- Open in File Explorer
- Open in VS Code
- Copy Path / Copy Relative Path
- Delete (moves to the Recycle Bin)
- Refresh (folders)
- Remove from File View (additional roots only)

## Drag and drop

- Drag files and folders out of File View (standard `FileDrop`)
- Drop from File Explorer or Solution Explorer into a folder in the tree
- Hold Ctrl to copy; otherwise move when allowed

## Live updates

File system watchers keep expanded folders in sync when files change on
disk.

## Get involved

Found a bug or have an idea? Open an issue or pull request on the
[GitHub repo][repo].
