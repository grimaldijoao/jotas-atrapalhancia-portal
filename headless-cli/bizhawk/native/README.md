# Native DKC3 .ATRAPALHANCIA package

The modified BizHawk loader selects the game module by the clean ROM's
SHA-1 and discovers public static `Task` methods on the existing
`DonkeyKongCountry3` game class. The portal uses the same reward metadata.
This build adds `BananaDamageToggle(string username)`, registered under
`bananadamagetoggle`, to the archived DKC3 module **without removing its
original methods**. It subscribes to BizHawk's native frame callback, uses
the shared memory domains, and removes its own subscriber when the game
is disposed. No Lua, ROM patch, instruction callback, or new emulator API.

## Files for the two existing deployment roles

- **BizHawk module:** `D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9.atrapalhancia`,
  the key for the clean DKC3 USA (En/Fr) ROM. The archived distribution
  fetches the hash-named module from storage on load. Copying a DLL into its
  cache alone does not select an unpublished build.
- **Portal reward assembly:** `Atrapalhancias/DonkeyKongCountry3.dll`.
  Use the same compiled bytes under this name when configuring rewards.
  The reward is labeled **Bananas perigosas: ligar/desligar**. Each redemption
  toggles it, and a fresh module starts off.

Test or deploy to a staging copy first. Back up the old module and portal DLL
and swap both together if promoting the change. The smoke test does not contact
Twitch, Firebase or the legacy module's external assets. No live slot or reward
was changed.

## Rebuild from the archive

The DKC3 game source is not present in the available repos. The build therefore
merges the small C# companion into the exact archived module as a build step.
It refuses a different source module or an existing output filename. If the
original C# project is recovered, use the source-level partial integration
instead; the packer is not for other versions of the DLL.

Requires the .NET 8 SDK. From the portal root, extract the reference DLLs from
`old/Atrapalhancias.zip` to a local directory (on Windows, the matching
distribution's `dll` folder works). Set `BIZHAWK_DLLS` to that absolute
directory and `NET48_REFS` to the .NET Framework 4.8 reference assembly
directory. The directory can also be obtained from the restored
`Microsoft.NETFramework.ReferenceAssemblies.net48` package:
`~/.nuget/packages/microsoft.netframework.referenceassemblies.net48/1.0.3/build/.NETFramework/v4.8`.

```sh
N=headless-cli/bizhawk/native
HASH=D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9
dotnet build "$N/BananaDamageNative.csproj" -c Release -p:BizHawkLibDir="$BIZHAWK_DLLS"
dotnet run --project "$N/Pack/PackNative.csproj" -c Release -- \
  "old/$HASH.atrapalhancia" "$N/bin/Release/net48/BananaDamageNative.dll" \
  "$BIZHAWK_DLLS" "$NET48_REFS" "/tmp/$HASH.atrapalhancia"
dotnet run --project "$N/Smoke/SmokeNative.csproj" -c Release \
  -p:BizHawkLibDir="$BIZHAWK_DLLS" -- "old/$HASH.atrapalhancia" "/tmp/$HASH.atrapalhancia"
```

The compiled module is self-contained relative to the existing BizHawk
distribution. There is no companion DLL to install. The smoke test loads the
module through the same reflection convention and checks that it preserves all
original reward methods. Using mock WRAM, it exercises the real merged native
`OnLoad`, reward handler, frame callback, and cleanup.
