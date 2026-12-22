<#
.SYNOPSIS
    Picks the TeamCity builds that a newer commit of the same pull request has made pointless.

.DESCRIPTION
    Used by .github/scripts/queue-teamcity-build.ps1. Given queued and running builds of one build
    configuration, returns those that were queued by that script for the same pull request and the same
    branch, but for another commit.

    The build comment is the only evidence used, because it is the only place that carries the pull request
    and the commit: every build of these configurations reports the TeamCity branch "trunk". A build
    without that exact comment (a VCS-triggered master build, a manual dispatch, a build a person started)
    is never returned. A build that is already being cancelled is not returned either, so that it is not
    stopped a second time while its cleanup steps remove the deployed Creatio.

    HeadSha must be the CURRENT head of the pull request; with an older commit this would return the build
    of the newer one. A re-run of a workflow run replays the commit of its original event, so only a first
    attempt selects anything. A first attempt cannot be stale: the workflow's concurrency group cancels it
    as soon as a newer commit starts a run.

    A build that started between the queue and the running lookups is in Builds twice and is returned once.

    Kept free of network access so clio.tests (SupersededTeamCityBuildSelectorTests) can run it in-process
    on hand-made builds. ASCII only and Windows PowerShell 5.1 compatible: the trigger jobs use
    `shell: powershell`.

.PARAMETER Builds
    Items of the TeamCity REST `build` array (objects with id, comment.text and, when cancelled, canceledInfo).

.PARAMETER PullRequestNumber
    The pull request number. Anything that is not a number (a manual dispatch) selects nothing.

.PARAMETER HeadRef
    The head branch of the pull request.

.PARAMETER HeadSha
    The full SHA of the pull request's current head commit. Anything else selects nothing.

.PARAMETER RunAttempt
    GITHUB_RUN_ATTEMPT of the workflow run. Anything but 1 selects nothing.
#>
param(
    [AllowNull()]
    [AllowEmptyCollection()]
    [object[]] $Builds,

    [AllowEmptyString()]
    [string] $PullRequestNumber,

    [AllowEmptyString()]
    [string] $HeadRef,

    [AllowEmptyString()]
    [string] $HeadSha,

    [AllowEmptyString()]
    [string] $RunAttempt
)

$ErrorActionPreference = "Stop"

if ($RunAttempt -ne '1' -or $PullRequestNumber -notmatch '^[0-9]+$' -or $HeadSha -notmatch '^[0-9a-f]{40}$' -or
    [string]::IsNullOrWhiteSpace($HeadRef)) {
    return
}

# Mirrors the comment queue-teamcity-build.ps1 writes: "clio PR #<number> (<branch> @ <sha>) - <label> ...".
$commentPattern = '^clio PR #{0} \({1} @ (?<sha>[0-9a-f]{{40}})\) - ' -f $PullRequestNumber, [regex]::Escape($HeadRef)

$seen = @{}
foreach ($build in $Builds) {
    if ($null -eq $build -or $null -eq $build.comment -or $null -ne $build.canceledInfo) { continue }
    $match = [regex]::Match([string]$build.comment.text, $commentPattern)
    if ($match.Success -and $match.Groups['sha'].Value -ne $HeadSha -and -not $seen.ContainsKey([string]$build.id)) {
        $seen[[string]$build.id] = $true
        $build
    }
}
