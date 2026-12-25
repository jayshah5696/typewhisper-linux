using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TypeWhisper.Linux.Services.Insertion;

/// <summary>
///     Finds the physical key that types a letter in the user's layout. ydotool presses physical
///     keys, and the key that types Z on a US keyboard types W on a French one, where Ctrl+W
///     closes the tab. The X server (or XWayland, which gets its map from the compositor) knows.
/// </summary>
internal static partial class KeyboardLayoutKeys
{
    // X key codes are the kernel's key codes plus 8.
    private const int KernelKeyCodeOffset = 8;
    private const int LayoutCount = 4;
    private const string Lib = "libX11.so.6";

    /// <summary>The kernel key code for <paramref name="letter" />, or null when it is not certain.</summary>
    public static int? FindKernelKeyCode(char letter)
    {
        try
        {
            var display = XOpenDisplay(null);
            if (display == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                XDisplayKeycodes(display, out var first, out var last);
                return FindOnlyKey(letter, first, last, (code, layout) =>
                    XkbKeycodeToKeysym(display, (byte)code, layout, 0));
            }
            finally
            {
                _ = XCloseDisplay(display);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Trace.WriteLine($"[KeyboardLayoutKeys] {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // Which of several configured layouts is active is not reliably known, so layouts that
    // disagree about the key give no answer.
    internal static int? FindOnlyKey(char letter, int firstCode, int lastCode, Func<int, int, nuint> keysymAt)
    {
        int? found = null;
        for (var layout = 0; layout < LayoutCount; layout++)
        {
            for (var code = firstCode; code <= lastCode; code++)
            {
                if (keysymAt(code, layout) != letter)
                {
                    continue;
                }

                if (found is { } other && other != code)
                {
                    return null;
                }

                found = code;
                break;
            }
        }

        return found - KernelKeyCodeOffset;
    }

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr XOpenDisplay(string? name);

    [LibraryImport(Lib)]
    private static partial int XCloseDisplay(IntPtr display);

    [LibraryImport(Lib)]
    private static partial int XDisplayKeycodes(IntPtr display, out int first, out int last);

    [LibraryImport(Lib)]
    private static partial nuint XkbKeycodeToKeysym(IntPtr display, byte code, int group, int level);
}
