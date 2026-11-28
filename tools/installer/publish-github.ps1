# Publishes a release to the public GitHub repository (#81): the files of the release tag as one commit, the tag, a GitHub release
# with its notes and the installer.
#
#   tools\installer\publish-github.ps1                 # the release of the version in Directory.Build.props (tag v<version>)
#   tools\installer\publish-github.ps1 -DryRun         # only builds the commit in artifacts\github, pushes nothing
#
# The public repository starts with a fresh history (owner decision on #81): each release is one commit on top of the last one, so
# the development history on Gitea stays private. The commits use the owner's GitHub noreply address.
#
# Needs: the tag on Gitea and the installer from tools\installer\build-release.ps1 (artifacts\Drumpilot-Setup-<version>.exe), and
# a GitHub token in GITHUB_TOKEN that may create the repository, push and create releases (fine-grained: Contents and
# Administration read/write for the repository, or classic: public_repo). With GITEA_TOKEN set, the release notes are taken from the
# Gitea release of the same tag; else from -NotesFile.
param(
    [switch]$DryRun,
    [string]$NotesFile,
    [string]$Repository = 'steve41993/Drumpilot',
    [string]$Author = "Stefan H$([char]0xE4)rer", # the a-umlaut as a code: Windows PowerShell 5.1 reads a script without BOM as ANSI
    [string]$AuthorEmail = '130232414+steve41993@users.noreply.github.com'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
$tag = "v$version"
& git -C $root rev-parse -q --verify "refs/tags/$tag" | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Tag $tag not found: tag main first (docs/workflow.md, milestone completion)." }
$setup = Join-Path $root "artifacts\Drumpilot-Setup-$version.exe"
if (-not (Test-Path $setup)) { throw "$setup not found: build it from the tag with tools\installer\build-release.ps1." }
if (-not $DryRun -and -not $env:GITHUB_TOKEN) { throw 'Set GITHUB_TOKEN to a GitHub token for the repository.' }

$api = "https://api.github.com/repos/$Repository"
$headers = @{ Authorization = "Bearer $env:GITHUB_TOKEN"; Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
$remote = "https://github.com/$Repository.git"
# The token goes to git as a header, not in the URL, so it does not end up in .git/config or the process list.
$auth = 'AUTHORIZATION: basic ' + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("x-access-token:$env:GITHUB_TOKEN"))
function Invoke-Git { & git -c core.autocrlf=false -c "http.extraheader=$auth" @args; if ($LASTEXITCODE -ne 0) { throw "git $args failed." } }

# The repository: created public on the first release.
$exists = $true
if (-not $DryRun) {
    try { Invoke-RestMethod $api -Headers $headers | Out-Null } catch { $exists = $false }
    if (-not $exists) {
        $name = $Repository.Split('/')[1]
        $create = @{ name = $name; description = 'Practice app for electronic drum kits: live feedback on the notation, courses, statistics'
            private = $false; has_wiki = $false; has_projects = $false } | ConvertTo-Json
        Invoke-RestMethod 'https://api.github.com/user/repos' -Method Post -Headers $headers -ContentType 'application/json; charset=utf-8' `
            -Body ([Text.Encoding]::UTF8.GetBytes($create)) | Out-Null
        Write-Host "Created https://github.com/$Repository"
    }
}

# The working copy: the public history, with the files of the tag in place of the last release's. It lies outside the Drumpilot
# repository, so a git command there can never fall back to the Gitea repository and its history.
$work = Join-Path ([IO.Path]::GetTempPath()) 'Drumpilot-github'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
$published = $false
if (-not $DryRun -and $exists) { & git -c "http.extraheader=$auth" ls-remote --exit-code $remote main *> $null; $published = $LASTEXITCODE -eq 0 }
if ($published) { Invoke-Git clone --quiet --branch main $remote $work }
else { New-Item -ItemType Directory $work | Out-Null; Invoke-Git -C $work init --quiet -b main }
Get-ChildItem $work -Force | Where-Object Name -ne '.git' | Remove-Item -Recurse -Force
$archive = Join-Path $root 'artifacts\github.tar'
Invoke-Git -C $root archive --format=tar -o $archive $tag
& tar -xf $archive -C $work
if ($LASTEXITCODE -ne 0) { throw 'Unpacking the release files failed.' }
Remove-Item $archive

Invoke-Git -C $work add --all
# Author and committer for this commit and tag only (not set in the environment, which would outlive the script in the session).
Invoke-Git -C $work -c "user.name=$Author" -c "user.email=$AuthorEmail" commit --quiet --allow-empty -m "Drumpilot $version"
Invoke-Git -C $work -c "user.name=$Author" -c "user.email=$AuthorEmail" tag -a $tag -m "Drumpilot $version"
$files = (& git -C $work ls-files | Measure-Object).Count
Write-Host "Commit 'Drumpilot $version' with $files files in $work"

# Guards (#81): the public history must never contain a commit of the Gitea repository (its history stays private). Checked on what
# would be pushed: the working copy is its own repository, every commit on its main is a release commit "Drumpilot <version>" by
# the noreply address, and no commit of the Gitea repository (its first commit and the release tag's commit) exists in it.
$top = (& git -C $work rev-parse --show-toplevel).Trim()
if ([IO.Path]::GetFullPath($top).TrimEnd('\', '/') -ne [IO.Path]::GetFullPath($work).TrimEnd('\', '/')) {
    throw "Stopped: $work is not its own repository (git found $top)."
}
foreach ($line in & git -C $work log main --format='%H|%ae|%ce|%s') {
    $hash, $author, $committer, $subject = $line -split '\|', 4
    if ($author -ne $AuthorEmail -or $committer -ne $AuthorEmail -or $subject -notmatch '^Drumpilot \d+(\.\d+){2,3}$') {
        throw "Stopped: commit $hash ('$subject', $author) is not a release commit; the public history takes release commits only."
    }
}
$private = @((& git -C $root rev-list --max-parents=0 HEAD), (& git -C $root rev-list -n 1 $tag)) | ForEach-Object { $_.Trim() }
foreach ($hash in $private) {
    # -q: silent when it is missing (the good case), so Windows PowerShell does not turn git's message into an error.
    & git -C $work rev-parse -q --verify "$hash^{commit}" | Out-Null
    if ($LASTEXITCODE -eq 0) { throw "Stopped: commit $hash of the Gitea repository is in the public history." }
}
Write-Host ('Checked: {0} release commit(s), none from the Gitea history.' -f (& git -C $work rev-list --count main))
if ($DryRun) { Write-Host 'Dry run: nothing pushed.'; return }
Invoke-Git -C $work push --quiet $remote main $tag

# The release, with the notes of the Gitea release (without its pull request line: those numbers are the private tracker's).
# A plain string: Get-Content -Raw adds file properties in Windows PowerShell 5.1, which ConvertTo-Json writes as an object.
if ($NotesFile) { $notes = [IO.File]::ReadAllText((Resolve-Path $NotesFile).Path, [Text.Encoding]::UTF8) }
elseif ($env:GITEA_TOKEN) {
    # The Gitea repository: this repository's origin remote (https://<server>/<owner>/<repository>.git).
    $origin = (& git -C $root remote get-url origin).Trim()
    if ($origin -notmatch '^(https?://[^/]+)/([^/]+/[^/]+?)(\.git)?$') { throw "Cannot read the Gitea repository from '$origin'." }
    $gitea = "$($Matches[1])/api/v1/repos/$($Matches[2])"
    $notes = (Invoke-RestMethod "$gitea/releases/tags/$tag" -Headers @{ Authorization = "token $env:GITEA_TOKEN" }).body
    $notes = ($notes -split "`n" | Where-Object { $_ -notmatch '^Details: pull request' }) -join "`n"
}
else { throw 'Set GITEA_TOKEN (notes from the Gitea release) or pass -NotesFile.' }
$body = @{ tag_name = $tag; name = "Drumpilot $version"; body = $notes } | ConvertTo-Json
$release = Invoke-RestMethod "$api/releases" -Method Post -Headers $headers -ContentType 'application/json; charset=utf-8' `
    -Body ([Text.Encoding]::UTF8.GetBytes($body))
$name = Split-Path $setup -Leaf
$upload = "https://uploads.github.com/repos/$Repository/releases/$($release.id)/assets?name=$name"
Invoke-RestMethod $upload -Method Post -Headers $headers -ContentType 'application/octet-stream' -InFile $setup | Out-Null

# LGPL-2.1 (SoundTouch.Net, shipped as SoundTouch.Net.dll): its source for the shipped version, from the same place as the
# installer (THIRD-PARTY-NOTICES.md).
[xml]$packages = Get-Content (Join-Path $root 'Directory.Packages.props')
$soundTouch = ($packages.Project.ItemGroup.PackageVersion | Where-Object { $_.Include -eq 'SoundTouch.Net' }).Version
$source = Join-Path $root "artifacts\SoundTouch.Net-$soundTouch-source.zip"
Invoke-WebRequest "https://github.com/owoudenberg/soundtouch.net/archive/refs/tags/$soundTouch.zip" -OutFile $source -UseBasicParsing
$upload = "https://uploads.github.com/repos/$Repository/releases/$($release.id)/assets?name=SoundTouch.Net-$soundTouch-source.zip"
Invoke-RestMethod $upload -Method Post -Headers $headers -ContentType 'application/zip' -InFile $source | Out-Null

# winget (#176) downloads without a login: the asset must be readable anonymously.
$url = "https://github.com/$Repository/releases/download/$tag/$name"
$status = (Invoke-WebRequest $url -Method Head -UseBasicParsing).StatusCode
Write-Host "Released $($release.html_url) (${url}: HTTP $status)"
