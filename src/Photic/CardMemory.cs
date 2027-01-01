using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Photic
{
    /// How much memory of the graphics card the game uses, and how much Windows lets it use. From Windows itself (DXGI), because Unity only knows how much the card has.
    public static class CardMemory
    {
        [DllImport("dxgi")] private static extern int CreateDXGIFactory1(ref Guid what, out IntPtr factory);
        [StructLayout(LayoutKind.Sequential)] private struct Use { public ulong Budget, Used, CanReserve, Reserved; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Next(IntPtr factory, uint i, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Describe(IntPtr adapter, IntPtr text);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Ask(IntPtr adapter, uint node, int group, out Use use);
        private static T Call<T>(IntPtr o, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size));
        private static IntPtr _card; private static Ask _ask;

        /// Finds the card the game runs on. On the main thread, once.
        internal static void Begin()
        {
            try
            {
                var factoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); var cardId = new Guid("645967a4-1392-4310-a798-8053ce3e93fd"); // IDXGIFactory1, IDXGIAdapter3
                if (CreateDXGIFactory1(ref factoryId, out var factory) < 0) return; var next = Call<Next>(factory, 12); var text = Marshal.AllocHGlobal(512);
                for (uint i = 0; _card == IntPtr.Zero && next(factory, i, out var adapter) >= 0; i++)
                {
                    // The name takes 256 bytes, then come the numbers of the maker and of the card.
                    if (Call<Describe>(adapter, 8)(adapter, text) >= 0 && Marshal.ReadInt32(text, 256) == SystemInfo.graphicsDeviceVendorID && Marshal.ReadInt32(text, 260) == SystemInfo.graphicsDeviceID && Marshal.QueryInterface(adapter, ref cardId, out var card) >= 0) { _ask = Call<Ask>(card, 14); _card = card; }
                    Marshal.Release(adapter);
                }
                Marshal.FreeHGlobal(text); Marshal.Release(factory);
            }
            catch (Exception e) { Plugin.Log.LogWarning("the memory of the graphics card can't be read: " + e.Message); }
        }
        /// In bytes; false when it can't be read. Works on every thread.
        public static bool Read(out ulong used, out ulong most) { used = most = 0; if (_card == IntPtr.Zero || _ask(_card, 0, 0, out var u) < 0) return false; used = u.Used; most = u.Budget; return true; }
    }
}
