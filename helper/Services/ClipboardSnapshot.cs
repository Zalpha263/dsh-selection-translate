using System.Runtime.InteropServices;
using DshSelectionHelper.Native;

namespace DshSelectionHelper.Services;

/// <summary>
/// Best-effort snapshot of the Windows clipboard. Common global-memory formats
/// (Unicode/ANSI text, HTML Format, Rich Text Format, DIB/DIBV5, HDROP, PNG, and
/// other registered formats) are copied byte-for-byte; bitmap, palette, and
/// metafile handles are duplicated. A format that cannot be copied safely is
/// skipped and counted instead of blocking text capture for every other format.
/// </summary>
internal sealed class ClipboardSnapshot : IDisposable
{
    private const int MaxFormatBytes = 512 * 1024 * 1024;

    private enum ItemKind
    {
        Global,
        Bitmap,
        Palette,
        EnhMetaFile,
        MetaFilePict
    }

    private sealed class Item
    {
        public uint Format;
        public ItemKind Kind;
        public byte[]? Bytes;
        public IntPtr Handle;
        public int Width;
        public int Height;
        public int Mm;
        public int XExt;
        public int YExt;
    }

    private readonly List<Item> _items;
    private bool _disposed;

    /// <summary>Formats present in the original clipboard that could not be captured.</summary>
    public int SkippedFormatCount { get; }

    private ClipboardSnapshot(List<Item> items, int skippedFormatCount)
    {
        _items = items;
        SkippedFormatCount = skippedFormatCount;
    }

    public int FormatCount => _items.Count;

    public static bool TryCapture(out ClipboardSnapshot? snapshot, out string error)
    {
        snapshot = null;
        error = string.Empty;
        var items = new List<Item>();
        var skippedFormatCount = 0;

        var opened = false;
        for (var attempt = 0; attempt < 7; attempt++)
        {
            if (NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                opened = true;
                break;
            }

            Thread.Sleep(10 + attempt * 6);
        }

        if (!opened)
        {
            error = "剪贴板正被其他程序占用，无法备份";
            return false;
        }

        var complete = false;
        try
        {
            uint format = 0;
            while (true)
            {
                Marshal.SetLastPInvokeError(0);
                format = NativeMethods.EnumClipboardFormats(format);
                if (format == 0)
                {
                    if (Marshal.GetLastWin32Error() != 0)
                    {
                        error = "无法枚举剪贴板内容";
                        return false;
                    }

                    if (items.Count == 0 && skippedFormatCount > 0)
                    {
                        error = "剪贴板原内容无法安全备份";
                        return false;
                    }

                    complete = true;
                    break;
                }

                if (!TryCaptureFormat(format, out var item, out error))
                {
                    skippedFormatCount++;
                    continue;
                }

                if (item is not null)
                {
                    items.Add(item);
                }
            }
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException or ExternalException)
        {
            error = "剪贴板内容过大或无法备份";
            return false;
        }
        finally
        {
            NativeMethods.CloseClipboard();
            if (!complete)
            {
                foreach (var item in items)
                {
                    DisposeItem(item);
                }

                items.Clear();
            }
        }

        snapshot = new ClipboardSnapshot(items, skippedFormatCount);
        return true;
    }

    private static bool TryCaptureFormat(uint format, out Item? item, out string error)
    {
        item = null;
        error = string.Empty;
        try
        {
            switch (format)
            {
                case NativeMethods.CF_BITMAP:
                    return TryCaptureBitmap(format, out item, out error);
                case NativeMethods.CF_PALETTE:
                    return TryCapturePalette(format, out item, out error);
                case NativeMethods.CF_ENHMETAFILE:
                    return TryCaptureEnhMetaFile(format, out item, out error);
                case NativeMethods.CF_METAFILEPICT:
                    return TryCaptureMetaFilePict(format, out item, out error);
                default:
                    if (IsGlobalMemoryFormat(format))
                    {
                        return TryCaptureGlobal(format, out item, out error);
                    }

                    error = "剪贴板含有暂不支持备份的格式";
                    return false;
            }
        }
        catch (Exception exception) when (exception is OutOfMemoryException or OverflowException or ExternalException)
        {
            error = "剪贴板内容过大或无法备份";
            return false;
        }
    }

    private static bool IsGlobalMemoryFormat(uint format)
    {
        return format switch
        {
            NativeMethods.CF_TEXT => true,
            NativeMethods.CF_SYLK => true,
            NativeMethods.CF_DIF => true,
            NativeMethods.CF_TIFF => true,
            NativeMethods.CF_OEMTEXT => true,
            NativeMethods.CF_DIB => true,
            NativeMethods.CF_PENDATA => true,
            NativeMethods.CF_RIFF => true,
            NativeMethods.CF_WAVE => true,
            NativeMethods.CF_UNICODETEXT => true,
            NativeMethods.CF_HDROP => true,
            NativeMethods.CF_LOCALE => true,
            NativeMethods.CF_DIBV5 => true,
            >= 0xC000 and <= 0xFFFF => true, // registered formats: HTML Format, Rich Text Format, PNG, ...
            _ => false
        };
    }

    private static bool TryCaptureGlobal(uint format, out Item? item, out string error)
    {
        item = null;
        error = string.Empty;
        var source = NativeMethods.GetClipboardData(format);
        if (source == IntPtr.Zero)
        {
            error = "无法读取剪贴板内容";
            return false;
        }

        var size = NativeMethods.GlobalSize(source);
        if (size == 0 || size > MaxFormatBytes)
        {
            error = "剪贴板内容为空或过大，无法备份";
            return false;
        }

        var pointer = NativeMethods.GlobalLock(source);
        if (pointer == IntPtr.Zero)
        {
            error = "无法读取剪贴板内容";
            return false;
        }

        try
        {
            var bytes = new byte[checked((int)size)];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            item = new Item { Format = format, Kind = ItemKind.Global, Bytes = bytes };
            return true;
        }
        finally
        {
            NativeMethods.GlobalUnlock(source);
        }
    }

    private static bool TryCaptureBitmap(uint format, out Item? item, out string error)
    {
        item = null;
        error = string.Empty;
        var source = NativeMethods.GetClipboardData(format);
        if (source == IntPtr.Zero
            || NativeMethods.GetObjectBitmap(source, Marshal.SizeOf<BITMAP>(), out var bitmap) == 0
            || bitmap.bmWidth <= 0
            || bitmap.bmHeight <= 0)
        {
            error = "剪贴板中的图片无法备份";
            return false;
        }

        var copy = NativeMethods.CopyImage(source, NativeMethods.IMAGE_BITMAP, bitmap.bmWidth, bitmap.bmHeight, 0);
        if (copy == IntPtr.Zero)
        {
            error = "剪贴板中的图片无法备份";
            return false;
        }

        item = new Item
        {
            Format = format,
            Kind = ItemKind.Bitmap,
            Handle = copy,
            Width = bitmap.bmWidth,
            Height = bitmap.bmHeight
        };
        return true;
    }

    private static bool TryCapturePalette(uint format, out Item? item, out string error)
    {
        item = null;
        error = string.Empty;
        var source = NativeMethods.GetClipboardData(format);
        if (source == IntPtr.Zero)
        {
            error = "剪贴板中的调色板无法备份";
            return false;
        }

        const int capacity = 4 + 256 * 4;
        var buffer = Marshal.AllocHGlobal(capacity);
        try
        {
            var copied = NativeMethods.GetObjectRaw(source, capacity, buffer);
            if (copied < 4)
            {
                error = "剪贴板中的调色板无法备份";
                return false;
            }

            var entries = Marshal.ReadInt16(buffer, 2) & 0xFFFF;
            if (entries > 256)
            {
                error = "剪贴板中的调色板无法备份";
                return false;
            }

            var length = 4 + entries * 4;
            var bytes = new byte[length];
            Marshal.Copy(buffer, bytes, 0, length);

            // Prove that the palette can be reconstructed before touching the clipboard.
            var check = CreatePaletteFromBytes(bytes);
            if (check == IntPtr.Zero)
            {
                error = "剪贴板中的调色板无法备份";
                return false;
            }

            NativeMethods.DeleteObject(check);
            item = new Item { Format = format, Kind = ItemKind.Palette, Bytes = bytes };
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool TryCaptureEnhMetaFile(uint format, out Item? item, out string error)
    {
        item = null;
        error = string.Empty;
        var source = NativeMethods.GetClipboardData(format);
        var copy = source != IntPtr.Zero ? NativeMethods.CopyEnhMetaFileW(source, null) : IntPtr.Zero;
        if (copy == IntPtr.Zero)
        {
            error = "剪贴板中的图元文件无法备份";
            return false;
        }

        item = new Item { Format = format, Kind = ItemKind.EnhMetaFile, Handle = copy };
        return true;
    }

    private static bool TryCaptureMetaFilePict(uint format, out Item? item, out string error)
    {
        item = null;
        error = string.Empty;
        var source = NativeMethods.GetClipboardData(format);
        if (source == IntPtr.Zero || NativeMethods.GlobalSize(source) < (nuint)Marshal.SizeOf<METAFILEPICT>())
        {
            error = "剪贴板中的图元文件无法备份";
            return false;
        }

        METAFILEPICT picture;
        var pointer = NativeMethods.GlobalLock(source);
        if (pointer == IntPtr.Zero)
        {
            error = "剪贴板中的图元文件无法备份";
            return false;
        }

        try
        {
            picture = Marshal.PtrToStructure<METAFILEPICT>(pointer);
        }
        finally
        {
            NativeMethods.GlobalUnlock(source);
        }

        var copy = picture.hMF != IntPtr.Zero ? NativeMethods.CopyMetaFileW(picture.hMF, null) : IntPtr.Zero;
        if (copy == IntPtr.Zero)
        {
            error = "剪贴板中的图元文件无法备份";
            return false;
        }

        item = new Item
        {
            Format = format,
            Kind = ItemKind.MetaFilePict,
            Handle = copy,
            Mm = picture.mm,
            XExt = picture.xExt,
            YExt = picture.yExt
        };
        return true;
    }

    public bool TryRestore(out string error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        error = string.Empty;
        for (var attempt = 0; attempt < 7; attempt++)
        {
            if (!NativeMethods.OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(12 + attempt * 6);
                continue;
            }

            var restored = false;
            string? attemptError = null;
            try
            {
                if (!NativeMethods.EmptyClipboard())
                {
                    attemptError = "原剪贴板未能恢复";
                }
                else
                {
                    restored = true;
                    foreach (var item in _items)
                    {
                        if (!TryRestoreItem(item, out attemptError))
                        {
                            restored = false;
                            break;
                        }
                    }
                }
            }
            finally
            {
                NativeMethods.CloseClipboard();
            }

            if (restored)
            {
                return true;
            }

            error = attemptError ?? "原剪贴板未能恢复";
            Thread.Sleep(18 + attempt * 8);
        }

        if (error.Length == 0)
        {
            error = "剪贴板正被其他程序占用，原内容未能恢复";
        }

        return false;
    }

    private static bool TryRestoreItem(Item item, out string error)
    {
        error = string.Empty;
        if (item.Kind == ItemKind.MetaFilePict)
        {
            return TryRestoreMetaFilePict(item, out error);
        }

        IntPtr handle;
        switch (item.Kind)
        {
            case ItemKind.Global:
                handle = CreateGlobalFromBytes(item.Bytes!);
                break;
            case ItemKind.Bitmap:
                handle = NativeMethods.CopyImage(item.Handle, NativeMethods.IMAGE_BITMAP, item.Width, item.Height, 0);
                break;
            case ItemKind.Palette:
                handle = CreatePaletteFromBytes(item.Bytes!);
                break;
            case ItemKind.EnhMetaFile:
                handle = NativeMethods.CopyEnhMetaFileW(item.Handle, null);
                break;
            default:
                error = "原剪贴板未能恢复";
                return false;
        }

        if (handle == IntPtr.Zero)
        {
            error = "原剪贴板未能恢复";
            return false;
        }

        if (NativeMethods.SetClipboardData(item.Format, handle) == IntPtr.Zero)
        {
            FreeCopiedHandle(item.Kind, handle);
            error = "原剪贴板未能恢复";
            return false;
        }

        return true;
    }

    private static bool TryRestoreMetaFilePict(Item item, out string error)
    {
        error = string.Empty;
        var metaCopy = NativeMethods.CopyMetaFileW(item.Handle, null);
        if (metaCopy == IntPtr.Zero)
        {
            error = "原剪贴板未能恢复";
            return false;
        }

        var size = Marshal.SizeOf<METAFILEPICT>();
        var global = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (nuint)size);
        if (global == IntPtr.Zero)
        {
            NativeMethods.DeleteMetaFile(metaCopy);
            error = "原剪贴板未能恢复";
            return false;
        }

        var pointer = NativeMethods.GlobalLock(global);
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(global);
            NativeMethods.DeleteMetaFile(metaCopy);
            error = "原剪贴板未能恢复";
            return false;
        }

        Marshal.StructureToPtr(
            new METAFILEPICT { mm = item.Mm, xExt = item.XExt, yExt = item.YExt, hMF = metaCopy },
            pointer,
            false);
        NativeMethods.GlobalUnlock(global);

        if (NativeMethods.SetClipboardData(item.Format, global) == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(global);
            NativeMethods.DeleteMetaFile(metaCopy);
            error = "原剪贴板未能恢复";
            return false;
        }

        return true;
    }

    private static IntPtr CreateGlobalFromBytes(byte[] bytes)
    {
        var handle = NativeMethods.GlobalAlloc(NativeMethods.GMEM_MOVEABLE, (nuint)bytes.Length);
        if (handle == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var pointer = NativeMethods.GlobalLock(handle);
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.GlobalFree(handle);
            return IntPtr.Zero;
        }

        try
        {
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
        }
        finally
        {
            NativeMethods.GlobalUnlock(handle);
        }

        return handle;
    }

    private static IntPtr CreatePaletteFromBytes(byte[] bytes)
    {
        var buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            return NativeMethods.CreatePalette(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void FreeCopiedHandle(ItemKind kind, IntPtr handle)
    {
        switch (kind)
        {
            case ItemKind.Bitmap:
            case ItemKind.Palette:
                NativeMethods.DeleteObject(handle);
                break;
            case ItemKind.EnhMetaFile:
                NativeMethods.DeleteEnhMetaFile(handle);
                break;
            case ItemKind.Global:
                NativeMethods.GlobalFree(handle);
                break;
        }
    }

    private static void DisposeItem(Item item)
    {
        switch (item.Kind)
        {
            case ItemKind.Bitmap:
            case ItemKind.Palette:
                if (item.Handle != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(item.Handle);
                }

                break;
            case ItemKind.EnhMetaFile:
                if (item.Handle != IntPtr.Zero)
                {
                    NativeMethods.DeleteEnhMetaFile(item.Handle);
                }

                break;
            case ItemKind.MetaFilePict:
                if (item.Handle != IntPtr.Zero)
                {
                    NativeMethods.DeleteMetaFile(item.Handle);
                }

                break;
        }

        item.Handle = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var item in _items)
        {
            DisposeItem(item);
        }

        _items.Clear();
    }
}
