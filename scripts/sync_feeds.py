"""Publish SodiumXIV to the shared catalog before asking the legacy mirror to read it."""
import json
import os
import re
import subprocess
import time

SOURCE = "SodiumXIV"
TARGETS = (
    ("DalamudPlugins", "sync.yml", "pluginmaster.json"),
    ("LithiumXIV", "sync-feed.yml", "repo.json"),
)


def api(repo, path, *args, actions=False):
    env = os.environ.copy()
    token = env.pop("FEED_SYNC_TOKEN", "")
    if actions:
        if not token:
            raise RuntimeError("Missing FEED_SYNC_TOKEN. Scheduled sync remains enabled.")
        env["GH_TOKEN"] = token
    data = subprocess.check_output(
        ["gh", "api", f"repos/FirstMelody/{repo}/{path}", *args], env=env, timeout=60)
    return json.loads(data)


def published_version(repo, path):
    entries = api(repo, f"contents/{path}?ref=main", "-H", "Accept: application/vnd.github.raw+json")
    item, = [e for e in entries if e["InternalName"] == SOURCE]
    version = item["AssemblyVersion"]
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+\.0", version):
        raise ValueError(f"{repo}: invalid SodiumXIV version {version}")
    url = f"https://github.com/FirstMelody/SodiumXIV/releases/download/v{version.removesuffix('.0')}/SodiumXIV.zip"
    if item["DownloadLinkInstall"] != url or item["DownloadLinkUpdate"] != url:
        raise ValueError(f"{repo}: unexpected SodiumXIV links for {version}")
    print(f"{repo}/{path}: SodiumXIV {version}", flush=True)
    return tuple(map(int, version.split(".")))


def dispatch(repo, workflow):
    # Dispatch once. Only the lookup can safely be retried after a lost response.
    result = api(repo, f"actions/workflows/{workflow}/dispatches", "--method", "POST",
                 "-H", "X-GitHub-Api-Version: 2026-03-10", "-f", "ref=main", actions=True)
    run = result["workflow_run_id"]
    if not isinstance(run, int) or run <= 0:
        raise ValueError(f"No workflow run ID for {repo}")
    print(f"https://github.com/FirstMelody/{repo}/actions/runs/{run}", flush=True)
    deadline = time.monotonic() + 20 * 60
    failures = 0
    while time.monotonic() < deadline:
        try:
            status = api(repo, f"actions/runs/{run}", actions=True)
        except (subprocess.CalledProcessError, subprocess.TimeoutExpired):
            failures += 1
            if failures >= 4:
                raise
        else:
            failures = 0
            if status["conclusion"] == "success":
                return
            if status["conclusion"] is not None:
                raise RuntimeError(f"{repo} sync ended with {status['conclusion']}")
        time.sleep(10)
    raise TimeoutError(f"{repo} sync run {run} did not finish in 20 minutes")


def verify(repo, index, minimum):
    # After a write the Contents API may briefly return the previous revision.
    for delay in (0, 5, 10, 20):
        time.sleep(delay)
        try:
            actual = published_version(repo, index)
        except (subprocess.CalledProcessError, subprocess.TimeoutExpired):
            if delay == 20:
                raise
            continue
        if actual >= minimum:
            return actual
    raise RuntimeError(f"{repo}/{index} still behind {minimum}")


def main(tag=None):
    # A stale source read must not let every feed pass on the previous version.
    floor = tuple(map(int, tag.removeprefix("v").split("."))) + (0,) if tag else ()
    minimum = verify(SOURCE, "repo.json", floor)
    for repo, workflow, index in TARGETS:
        dispatch(repo, workflow)
        minimum = verify(repo, index, minimum)


if __name__ == "__main__":
    main(os.environ["GITHUB_REF_NAME"] if os.getenv("GITHUB_REF_TYPE") == "tag" else None)
