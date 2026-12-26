# Compiles the pixel shader of the new tab page with the compiler that is part of Windows.
$ErrorActionPreference = 'Stop'
$folder = Join-Path $PSScriptRoot '..\src\eWeb.UI\Controls'
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class ShaderCompiler {
  [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
  static extern int D3DCompile(byte[] source, IntPtr size, string name, IntPtr defines, IntPtr include, string entry, string target, uint flags, uint effect, out IntPtr code, out IntPtr errors);
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr GetPointer(IntPtr self);
  static byte[] Read(IntPtr blob) {
    IntPtr table = Marshal.ReadIntPtr(blob);
    var pointer = (GetPointer)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, 3 * IntPtr.Size), typeof(GetPointer));
    var size = (GetPointer)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table, 4 * IntPtr.Size), typeof(GetPointer));
    var data = new byte[(int)size(blob)]; Marshal.Copy(pointer(blob), data, 0, data.Length); Marshal.Release(blob); return data;
  }
  public static byte[] Compile(byte[] source, string target) {
    IntPtr code, errors;
    int result = D3DCompile(source, (IntPtr)source.Length, null, IntPtr.Zero, IntPtr.Zero, "main", target, 1u << 15, 0, out code, out errors);
    if (result < 0) throw new Exception(errors == IntPtr.Zero ? "Error " + result : System.Text.Encoding.ASCII.GetString(Read(errors)));
    return Read(code);
  }
}
'@
$code = [ShaderCompiler]::Compile([IO.File]::ReadAllBytes((Join-Path $folder 'Particles.hlsl')), 'ps_3_0')
[IO.File]::WriteAllBytes((Join-Path $folder 'Particles.ps'), $code)
"Particles.ps: $($code.Length) bytes"
