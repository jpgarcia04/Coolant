using System.Runtime.InteropServices;

// Coolant corre como administrador: las DLL nativas que usa (user32, kernel32, pdh, dxgi...) se buscan solo en System32,
// nunca junto al .exe. Así una DLL con el mismo nombre en la carpeta de Coolant no se carga con esos permisos.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
