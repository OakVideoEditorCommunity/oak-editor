#!/usr/bin/env bash
set -euo pipefail
base=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
nsi=$(<"$base/oak.nsi")
make=$(<"$base/make.sh")
[[ $nsi == *'$INSTDIR\oak-editor.exe'* ]]
[[ $nsi != *'Oak.Desktop.exe'* ]]
init=${nsi#*Function .onInit}
init=${init%%FunctionEnd*}
for dll in vcruntime140.dll vcruntime140_1.dll msvcp140.dll; do
    [[ $init == *"\"\$SYSDIR\\$dll\""* ]]
done
[[ $init == *'${GetOptions} $0 "/EXTRACT" $1'* ]]
[[ $init == *'IfErrors check_runtime'* ]]
[[ $init == *'Goto init_done'* ]]
[[ $init == *'${DisableX64FSRedirection}'* ]]
[[ $init == *'${EnableX64FSRedirection}'* ]]
[[ $nsi == *'https://aka.ms/vs/17/release/vc_redist.x64.exe'* ]]
[[ $nsi == *'VIProductVersion "${VERSION}"'* ]]
[[ $nsi == *'VIAddVersionKey "ProductVersion"'* ]]
[[ $nsi == *'VIAddVersionKey "FileVersion"'* ]]
[[ $make == *'stage=$(mktemp -d "$work/stage.XXXXXX")'* ]]
[[ $make == *"trap 'rm -rf -- \"\$stage\"' EXIT"* ]]
[[ $make == *'*.[Pp][Dd][Bb]) continue ;;'* ]]
[[ $make == *'compgen -G "$stage/*.pdb"'* ]]
[[ $make == *'cp "$OAK_OPP_READER" "$stage/oak-opp-reader.exe"'* ]]
[[ $make == *'OAK_OPP_READER does not exist'* ]]
[[ $make == *'oak-opp-reader.exe was not provided'* ]]
[[ $make == *'"-DVERSION=$pe_version"'* ]]
[[ $make == *'cygpath -w "$1"'* ]]
for path in '$out' '$stage' '$work/oak.ico' '$work/delete.nsh'; do
    [[ $make == *"$(printf 'nsis_path "%s"' "$path")"* ]]
done
python3 - "$base/../../Oak.Desktop/Oak.Desktop.csproj" <<'PY'
import sys
import xml.etree.ElementTree as ET
root = ET.parse(sys.argv[1]).getroot()
properties = {child.tag: child.text for group in root.findall("PropertyGroup") for child in group}
assert properties["VersionPrefix"] == "0.7.0"
assert properties["VersionSuffix"] == "beta"
assert properties["Product"] == "Oak Editor"
assert properties["AssemblyName"] == "oak-editor"
PY
