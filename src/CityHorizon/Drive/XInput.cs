using System;
using System.Runtime.InteropServices;

namespace CityHorizon
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct XInputGamepad
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct XInputState
    {
        public uint dwPacketNumber;
        public XInputGamepad Gamepad;
    }

    internal static class XInputReader
    {
        private const string Dll14 = "xinput1_4.dll";
        private const string Dll910 = "xinput9_1_0.dll";

        [DllImport(Dll14, EntryPoint = "XInputGetState")]
        private static extern int XInputGetState14(int dwUserIndex, out XInputState pState);

        [DllImport(Dll910, EntryPoint = "XInputGetState")]
        private static extern int XInputGetState910(int dwUserIndex, out XInputState pState);

        private static int s_mode = -1; // -1 unknown, 0 = none, 1 = 1_4, 2 = 9_1_0

        public static bool TryGetState(out XInputGamepad pad)
        {
            pad = default(XInputGamepad);
            if (s_mode == 0) return false;

            if (s_mode == 1 || s_mode == -1)
            {
                try
                {
                    XInputState st;
                    int r = XInputGetState14(0, out st);
                    if (s_mode == -1) s_mode = 1;
                    if (r == 0)
                    {
                        pad = st.Gamepad;
                        return true;
                    }
                    return false;
                }
                catch (DllNotFoundException)
                {
                    if (s_mode == 1) { s_mode = 0; return false; }
                }
                catch (EntryPointNotFoundException)
                {
                    if (s_mode == 1) { s_mode = 0; return false; }
                }
                catch (Exception)
                {
                    if (s_mode == 1) { s_mode = 0; return false; }
                }
            }

            if (s_mode == 2 || s_mode == -1)
            {
                try
                {
                    XInputState st;
                    int r = XInputGetState910(0, out st);
                    if (s_mode == -1) s_mode = 2;
                    if (r == 0)
                    {
                        pad = st.Gamepad;
                        return true;
                    }
                    return false;
                }
                catch (Exception)
                {
                    s_mode = 0;
                    return false;
                }
            }

            return false;
        }
    }
}