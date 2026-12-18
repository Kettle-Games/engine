# Runs Bards on Kettle under `dotnet watch`: edits to method bodies (Bards' scripts in C:\Projects\bards, the engine,
# the host) apply to the running game; changes .NET can't apply in place restart it, and the game comes back in the
# same scene with the player where they were (logs/session.json).
#   projects/bards/tools/watch.ps1                       # menu, as usual
#   projects/bards/tools/watch.ps1 --scene Assets/Overworld.unity --editor
$env:DOTNET_WATCH_RESTART_ON_RUDE_EDIT = "true"
$root = (Resolve-Path (Join-Path $PSScriptRoot "../../..")).Path
dotnet watch --project "$root/hosts/Bards" run -- @args
