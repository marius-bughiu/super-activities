using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

/// <summary>
/// Marks a file on Windows like OneDrive marks its files, which looks like a link but leads nowhere else. No driver knows this mark, so
/// nobody can open the file. A test sees an error where code that takes the file for a link leaves it out without a word.
/// </summary>
internal static class CloudFile
{
    internal static void Mark(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        const uint setReparsePoint = 0x900A4, tag = 0x42;
        byte[] mark = BitConverter.GetBytes(tag).Concat(new byte[] { 4, 0, 0, 0 }).Concat(Guid.NewGuid().ToByteArray()).Concat(new byte[] { 1, 2, 3, 4 }).ToArray();
        Assert.True(DeviceIoControl(file, setReparsePoint, mark, mark.Length, IntPtr.Zero, 0, out _, IntPtr.Zero), $"Error {Marshal.GetLastWin32Error()}");
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, byte[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
}
