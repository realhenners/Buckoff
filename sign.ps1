# Signs a release's setup file so that Buckoff's own updater will accept it.
#   sign.ps1 -NewKey          makes the signing key, once
#   sign.ps1 -Backup <file>   saves a password-protected copy of the key
#   sign.ps1 -Restore <file>  puts that copy back, on a new PC for example
#   sign.ps1 -Setup <file>    writes update.json next to the setup file
# The key stays in this Windows account's key store. It must never go on GitHub.
param([switch]$NewKey, [string]$Backup, [string]$Restore, [string]$Setup, [string]$Name = 'Buckoff updates')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Core
$exists = [Security.Cryptography.CngKey]::Exists($name)

if ($Backup -or $Restore) {
    # Windows PowerShell can't encrypt the key by itself, so Windows' crypto library does it.
    Add-Type 'using System;using System.Runtime.InteropServices;using System.Text;public static class Ncrypt{
[StructLayout(LayoutKind.Sequential)]struct Buf{public int Size,Type;public IntPtr Data;}[StructLayout(LayoutKind.Sequential)]struct Desc{public int Version,Count;public IntPtr Bufs;}[StructLayout(LayoutKind.Sequential)]struct Pbe{public int Iterations,SaltSize;public long Salt;}
[DllImport("ncrypt.dll",CharSet=CharSet.Unicode)]static extern int NCryptExportKey(Microsoft.Win32.SafeHandles.SafeNCryptKeyHandle key,IntPtr with,string type,ref Desc list,byte[] output,int size,out int needed,int flags);
public static byte[] Export(Microsoft.Win32.SafeHandles.SafeNCryptKeyHandle key,string password){
var salt=new byte[8];using(var r=System.Security.Cryptography.RandomNumberGenerator.Create())r.GetBytes(salt);
IntPtr pw=Marshal.StringToHGlobalUni(password),oid=Marshal.StringToHGlobalAnsi("1.2.840.113549.1.12.1.3"),pbe=Marshal.AllocHGlobal(16),bufs=Marshal.AllocHGlobal(48);
try{Marshal.WriteInt32(pbe,0,600000);Marshal.WriteInt32(pbe,4,8);Marshal.Copy(salt,0,pbe+8,8);
var b=new[]{new Buf{Size=(password.Length+1)*2,Type=46,Data=pw},new Buf{Size=24,Type=41,Data=oid},new Buf{Size=16,Type=42,Data=pbe}};
for(int i=0;i<3;i++)Marshal.StructureToPtr(b[i],bufs+i*16,false);
var d=new Desc{Version=0,Count=3,Bufs=bufs};int n;int e=NCryptExportKey(key,IntPtr.Zero,"PKCS8_PRIVATEKEY",ref d,null,0,out n,0);if(e!=0)throw new System.ComponentModel.Win32Exception(e);
var o=new byte[n];e=NCryptExportKey(key,IntPtr.Zero,"PKCS8_PRIVATEKEY",ref d,o,n,out n,0);if(e!=0)throw new System.ComponentModel.Win32Exception(e);Array.Resize(ref o,n);return o;}
finally{Marshal.ZeroFreeGlobalAllocUnicode(pw);Marshal.FreeHGlobal(oid);Marshal.FreeHGlobal(pbe);Marshal.FreeHGlobal(bufs);}}
[DllImport("ncrypt.dll",CharSet=CharSet.Unicode)]static extern int NCryptOpenStorageProvider(out IntPtr provider,string name,int flags);
[DllImport("ncrypt.dll",CharSet=CharSet.Unicode)]static extern int NCryptImportKey(IntPtr provider,IntPtr with,string type,ref Desc list,out IntPtr key,byte[] data,int size,int flags);
[DllImport("ncrypt.dll",CharSet=CharSet.Unicode)]static extern int NCryptSetProperty(IntPtr key,string name,ref int value,int size,int flags);
[DllImport("ncrypt.dll")]static extern int NCryptFinalizeKey(IntPtr key,int flags);[DllImport("ncrypt.dll")]static extern int NCryptFreeObject(IntPtr o);
static void Ok(int e){if(e!=0)throw new System.ComponentModel.Win32Exception(e);}
public static void Import(byte[] data,string password,string name){
IntPtr pw=Marshal.StringToHGlobalUni(password),nm=Marshal.StringToHGlobalUni(name),bufs=Marshal.AllocHGlobal(32),prov=IntPtr.Zero,key=IntPtr.Zero;
try{Marshal.StructureToPtr(new Buf{Size=(password.Length+1)*2,Type=46,Data=pw},bufs,false);Marshal.StructureToPtr(new Buf{Size=(name.Length+1)*2,Type=45,Data=nm},bufs+16,false);
var d=new Desc{Version=0,Count=2,Bufs=bufs};Ok(NCryptOpenStorageProvider(out prov,"Microsoft Software Key Storage Provider",0));
Ok(NCryptImportKey(prov,IntPtr.Zero,"PKCS8_PRIVATEKEY",ref d,out key,data,data.Length,0x400));int policy=1;Ok(NCryptSetProperty(key,"Export Policy",ref policy,4,0));Ok(NCryptFinalizeKey(key,0));}
finally{Marshal.ZeroFreeGlobalAllocUnicode(pw);Marshal.FreeHGlobal(nm);Marshal.FreeHGlobal(bufs);if(key!=IntPtr.Zero)NCryptFreeObject(key);if(prov!=IntPtr.Zero)NCryptFreeObject(prov);}}}' -ReferencedAssemblies System.Core
    $read = { param($ask) (New-Object Net.NetworkCredential '', (Read-Host $ask -AsSecureString)).Password }
}
$path = { param($file) $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($file) }

if ($Restore) {
    if ($exists) { throw 'There is already a key on this PC.' }
    [Ncrypt]::Import([IO.File]::ReadAllBytes((& $path $Restore)), (& $read 'Password for the backup'), $Name)
    $exists = $true
}
if ($NewKey) {
    if ($exists) { throw 'There is already a key. Replacing it would cut every installed copy off from updates.' }
    $options = New-Object Security.Cryptography.CngKeyCreationParameters
    $options.ExportPolicy = 'AllowExport' # so it can be backed up, but only encrypted
    [void][Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $name, $options)
    $exists = $true
}
if (-not $exists) { throw 'There is no signing key on this PC. Restore your backup, or run sign.ps1 -NewKey if there has never been one.' }
$key = [Security.Cryptography.CngKey]::Open($name)

# The standard header for a P-256 public key, then the point itself.
$point = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
$header = [Convert]::FromBase64String('MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE')
$public = [Convert]::ToBase64String([byte[]]($header + $point[8..71]))

if ($Backup) {
    $password = & $read 'Password for the backup'
    if ($password.Length -lt 12) { throw 'Use at least 12 characters.' }
    if ($password -cne (& $read 'Same again')) { throw 'Those were different.' }
    [IO.File]::WriteAllBytes((& $path $Backup), [Ncrypt]::Export($key.Handle, $password))
    "Saved to $Backup. Keep it, and the password, somewhere other than this PC."
}

if ($Setup) {
    $file = Get-Item $Setup
    if ($file.Name -notmatch '^Buckoff-Setup-(\d+\.\d+\.\d+)\.exe$') { throw 'Expected a file called Buckoff-Setup-1.2.3.exe.' }
    $version = $Matches[1]
    if (-not (Select-String -Path "$PSScriptRoot\Updates.cs" -SimpleMatch $public -Quiet)) { throw 'This key is not the one in Updates.cs, so Buckoff would refuse the update.' }
    $hash = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLower()
    $signer = New-Object Security.Cryptography.ECDsaCng $key
    $signer.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
    $signature = [Convert]::ToBase64String($signer.SignData([Text.Encoding]::UTF8.GetBytes("Buckoff $version $hash")))
    $out = Join-Path $file.DirectoryName 'update.json'
    [IO.File]::WriteAllText($out, (ConvertTo-Json ([ordered]@{ Version = $version; Sha256 = $hash; Signature = $signature })))
    "Signed $($file.Name). Upload $out to the same release."
}

"Public key: $public"
