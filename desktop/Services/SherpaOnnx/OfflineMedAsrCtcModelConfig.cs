using System.Runtime.InteropServices;

namespace SherpaOnnx
{
    [StructLayout(LayoutKind.Sequential)]
    public struct OfflineMedAsrCtcModelConfig
    {
        public OfflineMedAsrCtcModelConfig()
        {
            Model = "";
        }

        [MarshalAs(UnmanagedType.LPUTF8Str)]
        public string Model;
    }
}
