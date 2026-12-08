using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace hvhgg_essentials.Features;

/// <summary>
/// Blocks outgoing svc_PeerList messages by intercepting CNetChan::SendNetMessage.
/// Ported from Nukoooo/BlockPeerList (CounterStrikeSharp implementation).
/// </summary>
public static unsafe class BlockPeerListHook
{
    private const string WindowsSignature = "40 53 48 83 EC ? 48 89 6C 24 ? 48 8D 99 ? ? ? ? 48 89 7C 24 ? 41 0F B6 E8";
    private const string LinuxSignature = "55 48 89 E5 41 57 41 89 D7 41 56 4C 8D B7";
    private const int SvcPeerList = 60;
    private const int MaxVTableSlots = 128;
    private static readonly int GetNetMessageOffset = OperatingSystem.IsWindows() ? 0x18 : 0x20;
    private const int MessageIdOffset = 0x18;

    private static nint s_original;
    private static nint* s_slot;

    public static bool Install(ILogger logger)
    {
        if (s_slot != null)
            return true;

        var module = Path.Join(
            Server.GameDirectory,
            Constants.RootBinaryPath,
            $"{Constants.ModulePrefix}networksystem{Constants.ModuleSuffix}");

        var function = NativeAPI.FindSignature(
            module,
            OperatingSystem.IsWindows() ? WindowsSignature : LinuxSignature);

        if (function == 0)
        {
            logger.LogError("[RezTop] BlockPeerList: сигнатура CNetChan::SendNetMessage не найдена; защита не включена");
            return false;
        }

        var vtable = NativeAPI.FindVirtualTable(module, "CNetChan");
        if (vtable == 0)
        {
            logger.LogError("[RezTop] BlockPeerList: vtable CNetChan не найдена; защита не включена");
            return false;
        }

        var slot = FindSlot((nint*)vtable, function);
        if (slot == null)
        {
            // Diagnostic only: dump the resolved function and the first vtable entries.
            // This helps distinguish a stale signature from a changed vtable layout.
            var entries = new StringBuilder();
            var table = (nint*)vtable;
            for (var i = 0; i < MaxVTableSlots; i++)
            {
                if (i > 0) entries.Append(' ');
                entries.Append(i).Append(":0x")
                    .Append(((nuint)table[i]).ToString("X"));
            }

            logger.LogError(
                "[RezTop] BlockPeerList диагностика: module={Module}; SendNetMessage=0x{Function:X}; CNetChanVTable=0x{VTable:X}",
                module, (nuint)function, (nuint)vtable);
            logger.LogWarning("[RezTop] BlockPeerList vtable slots 0-127: {Entries}", entries.ToString());
            logger.LogError("[RezTop] BlockPeerList: метод отсутствует в vtable CNetChan; защита не включена");
            return false;
        }

        if (!InstallSlot(slot))
        {
            logger.LogError("[RezTop] BlockPeerList: не удалось изменить vtable; защита не включена");
            return false;
        }

        logger.LogInformation(
            "[RezTop] BlockPeerList включён: svc_PeerList блокируется (vtable slot {Slot})",
            slot - (nint*)vtable);
        return true;
    }

    public static bool Uninstall(ILogger logger)
    {
        var slot = s_slot;
        if (slot == null)
            return true;

        if (*slot != (nint)(delegate* unmanaged<nint, nint, int, byte>)&SendNetMessage
            || !WriteSlot(slot, s_original))
        {
            logger.LogError("[RezTop] BlockPeerList: не удалось восстановить CNetChan::SendNetMessage");
            return false;
        }

        s_slot = null;
        s_original = 0;
        logger.LogInformation("[RezTop] BlockPeerList выключен; оригинальный сетевой метод восстановлен");
        return true;
    }

    private static nint* FindSlot(nint* vtable, nint function)
    {
        for (var i = 0; i < MaxVTableSlots; i++)
        {
            if (vtable[i] == function)
                return vtable + i;
        }

        return null;
    }

    private static bool InstallSlot(nint* slot)
    {
        s_original = *slot;
        if (!WriteSlot(slot, (nint)(delegate* unmanaged<nint, nint, int, byte>)&SendNetMessage))
        {
            s_original = 0;
            return false;
        }

        s_slot = slot;
        return true;
    }

    [UnmanagedCallersOnly]
    private static byte SendNetMessage(nint channel, nint message, int bufType)
    {
        if (message != 0 && GetMessageId(message) == SvcPeerList)
            return 1;

        return ((delegate* unmanaged<nint, nint, int, byte>)s_original)(channel, message, bufType);
    }

    private static int GetMessageId(nint message)
    {
        var vtable = *(nint*)message;
        var info = ((delegate* unmanaged<nint, nint>) *(nint*)(vtable + GetNetMessageOffset))(message);
        return info == 0 ? -1 : *(int*)(info + MessageIdOffset);
    }

    private const uint PageReadWrite = 0x04;
    private const int ProtRead = 1;
    private const int ProtWrite = 2;
    private const int ProtExec = 4;

    private static bool WriteSlot(nint* slot, nint value)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!VirtualProtect(slot, (nuint)sizeof(nint), PageReadWrite, out var oldProtection))
                return false;

            *slot = value;
            VirtualProtect(slot, (nuint)sizeof(nint), oldProtection, out _);
            return true;
        }

        var pageSize = (nuint)Environment.SystemPageSize;
        var page = (nint)((nuint)slot & ~(pageSize - 1));
        var protection = GetProtection((nuint)slot);

        if (mprotect(page, pageSize, protection | ProtWrite) != 0)
            return false;

        *slot = value;
        mprotect(page, pageSize, protection);
        return true;
    }

    private static int GetProtection(nuint address)
    {
        foreach (var line in File.ReadLines("/proc/self/maps"))
        {
            var dash = line.IndexOf('-');
            var space = line.IndexOf(' ');

            if (dash < 0 || space < dash + 1 || line.Length < space + 4
                || !ulong.TryParse(line.AsSpan(0, dash), NumberStyles.HexNumber, null, out var start)
                || !ulong.TryParse(line.AsSpan(dash + 1, space - dash - 1), NumberStyles.HexNumber, null, out var end)
                || address < start || address >= end)
                continue;

            return (line[space + 1] == 'r' ? ProtRead : 0)
                   | (line[space + 2] == 'w' ? ProtWrite : 0)
                   | (line[space + 3] == 'x' ? ProtExec : 0);
        }

        return ProtRead;
    }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualProtect(void* address, nuint size, uint newProtection, out uint oldProtection);

    [DllImport("libc.so.6", SetLastError = true)]
    private static extern int mprotect(nint address, nuint length, int protection);
}
