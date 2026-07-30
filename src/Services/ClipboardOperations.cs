using System.Collections.Specialized;
using System.IO;
using System.Windows;

namespace FileView.Services
{
    /// <summary>
    /// Reads and writes the Windows shell file clipboard format so cut, copy, and paste
    /// interoperate with File Explorer, Solution Explorer, and any other shell client.
    /// </summary>
    internal static class ClipboardOperations
    {
        /// <summary>
        /// The shell format that tells a paste target whether the source was cut or copied.
        /// </summary>
        private const string PreferredDropEffect = "Preferred DropEffect";

        private const int DropEffectCopy = 5;
        private const int DropEffectMove = 2;

        public static bool Cut(IReadOnlyList<string> paths) => SetPaths(paths, isMove: true);

        public static bool Copy(IReadOnlyList<string> paths) => SetPaths(paths, isMove: false);

        /// <summary>
        /// Returns the file paths currently on the clipboard, or an empty list when the
        /// clipboard holds something else. <paramref name="isMove"/> is true when the source
        /// application put the paths there with a cut rather than a copy.
        /// </summary>
        public static IReadOnlyList<string> GetPaths(out bool isMove)
        {
            isMove = false;

            try
            {
                IDataObject? data = Clipboard.GetDataObject();
                if (data is null || !data.GetDataPresent(DataFormats.FileDrop, autoConvert: true))
                {
                    return Array.Empty<string>();
                }

                if (data.GetData(DataFormats.FileDrop, autoConvert: true) is not string[] files || files.Length == 0)
                {
                    return Array.Empty<string>();
                }

                isMove = ReadDropEffect(data) == DropEffectMove;

                return files
                    .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
                    .ToList();
            }
            catch (Exception ex)
            {
                ex.LogError();
                return Array.Empty<string>();
            }
        }

        public static bool HasPaths()
        {
            try
            {
                return Clipboard.ContainsFileDropList();
            }
            catch (Exception ex)
            {
                ex.LogError();
                return false;
            }
        }

        /// <summary>
        /// The clipboard is a shared OS resource that other processes lock regularly, so a
        /// failure here must never surface as an unhandled exception on the UI thread.
        /// </summary>
        private static bool SetPaths(IReadOnlyList<string> paths, bool isMove)
        {
            if (paths.Count == 0)
            {
                return false;
            }

            try
            {
                var list = new StringCollection();
                foreach (string path in paths)
                {
                    list.Add(path);
                }

                var data = new DataObject();
                data.SetFileDropList(list);
                data.SetData(PreferredDropEffect, CreateDropEffect(isMove ? DropEffectMove : DropEffectCopy));

                Clipboard.SetDataObject(data, copy: true);
                return true;
            }
            catch (Exception ex)
            {
                ex.LogError();
                return false;
            }
        }

        private static MemoryStream CreateDropEffect(int effect)
        {
            var stream = new MemoryStream(4);
            stream.Write(BitConverter.GetBytes(effect), 0, 4);
            stream.Position = 0;
            return stream;
        }

        private static int ReadDropEffect(IDataObject data)
        {
            try
            {
                if (!data.GetDataPresent(PreferredDropEffect))
                {
                    return DropEffectCopy;
                }

                if (data.GetData(PreferredDropEffect) is MemoryStream stream)
                {
                    byte[] bytes = stream.ToArray();
                    if (bytes.Length >= 4)
                    {
                        // The shell stores a DWORD bitmask; DROPEFFECT_MOVE is the only bit
                        // that changes the paste behaviour.
                        return (BitConverter.ToInt32(bytes, 0) & DropEffectMove) == DropEffectMove
                            ? DropEffectMove
                            : DropEffectCopy;
                    }
                }
            }
            catch (Exception ex)
            {
                ex.LogError();
            }

            return DropEffectCopy;
        }
    }
}
