#!/bin/sh
# Vendor BCnEncoder.NET into libs/ — the ONE-TIME dependency toll, made
# rerunnable for library upgrades. The game's Unity player is a pruned
# runtime (old Unsafe, no System.Numerics.Vectors, netstandard facade
# with no Vector4 forwards), so a NuGet dependency needs three pieces
# of surgery before it survives in-game (each learned from a failed
# launch, 2026-08-26 — see PLAN "REPLACE OWN BC ENCODER"):
#   1. ILRepack-merge CommunityToolkit + Unsafe INTO BCnEncoder.dll
#      (/internalize) — the game ships an OLD Unsafe and first-load
#      wins by simple name in the shared AppDomain.
#   2. Cecil-retarget System.Numerics typerefs netstandard ->
#      System.Numerics.Vectors (Retarget.cs) — the game's netstandard
#      facade has NO Vector4 forwards, so the normal route is a wall.
#   3. Ship the REAL System.Numerics.Vectors (NuGet netstandard2.0
#      build, actual IL — mono's GAC copy is a facade) + load it from
#      Boot.cs via LoadFrom + AssemblyResolve (modInfo byte-loads are
#      invisible to native typeref resolution).
# Inputs: nupkgs in $1 (default: downloads fresh). Output: libs/.
set -e
DIR="$(cd "$(dirname "$0")/../.." && pwd)"
WORK="${1:-$(mktemp -d)}"
cd "$WORK"
fetch() { [ -f "$2" ] || curl -sL "https://api.nuget.org/v3-flatcontainer/$1" -o "$2"; }
fetch "bcnencoder.net/2.3.0/bcnencoder.net.2.3.0.nupkg" bcn.nupkg
fetch "communitytoolkit.highperformance/8.4.0/communitytoolkit.highperformance.8.4.0.nupkg" toolkit.nupkg
fetch "system.runtime.compilerservices.unsafe/6.1.2/system.runtime.compilerservices.unsafe.6.1.2.nupkg" unsafe.nupkg
fetch "system.numerics.vectors/4.5.0/system.numerics.vectors.4.5.0.nupkg" vectors.nupkg
fetch "ilrepack/2.0.44/ilrepack.2.0.44.nupkg" ilrepack.nupkg
for p in bcn toolkit unsafe vectors ilrepack; do unzip -o -q $p.nupkg -d $p; done
dotnet exec ilrepack/tools/ILRepack.exe /internalize /out:merged.dll \
    "/lib:/games/SteamLibrary/steamapps/common/FOUNDRY/foundry_Data/Managed" \
    bcn/lib/netstandard2.1/BCnEncoder.dll \
    toolkit/lib/netstandard2.1/CommunityToolkit.HighPerformance.dll \
    unsafe/lib/netstandard2.0/System.Runtime.CompilerServices.Unsafe.dll
dotnet run --project "$DIR/tools/vendor-bcn" -- merged.dll "$DIR/libs/BCnEncoder.dll"
cp vectors/lib/netstandard2.0/System.Numerics.Vectors.dll "$DIR/libs/"
echo "vendored -> $DIR/libs/"
