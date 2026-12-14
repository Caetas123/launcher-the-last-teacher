import os
import subprocess
from pathlib import Path


def changed_paths(base):
    commit = f"{base}^{{commit}}"
    valid_base = base and subprocess.run(
        ["git", "cat-file", "-e", commit], capture_output=True, check=False
    ).returncode == 0
    if valid_base:
        command = ["git", "diff", "--name-only", "--no-renames", "-z", base, "HEAD", "--"]
    else:
        print("The base commit is unavailable. Planning against all tracked files.")
        command = ["git", "ls-files", "-z"]
    return [os.fsdecode(path) for path in subprocess.check_output(command).split(b"\0") if path]


def write_plan(plan):
    lines = [f"{key}={str(value).lower()}" for key, value in plan.items()]
    with Path(os.environ["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as output:
        output.write("\n".join(lines) + "\n")
    with Path(os.environ["GITHUB_STEP_SUMMARY"]).open("a", encoding="utf-8") as summary:
        summary.write("### Workflow plan\n\n")
        for key, enabled in plan.items():
            summary.write(f"- {key}: {'run' if enabled else 'skip'}\n")


SHARED_BUILD_FILES = {
    ".gitattributes",
    "Directory.Build.props",
    "Directory.Build.targets",
    "Directory.Packages.props",
    "NuGet.Config",
    "nuget.config",
    "global.json",
}
INSTALLER_FILES = {"launcher-version.txt", "scripts/build-installer.ps1"}
WORKFLOW_FILES = {
    ".github/workflows/launcher.yml",
    "scripts/plan_workflow.py",
    "scripts/test_workflow_plan.py",
}


def plan_for(paths, pull_request):
    shared_build = bool(SHARED_BUILD_FILES.intersection(paths))
    validate_workflow = pull_request and bool(WORKFLOW_FILES.intersection(paths))
    core = any(path.startswith("Core/") for path in paths)
    delivery = shared_build or core or bool(INSTALLER_FILES.intersection(paths)) or any(
        path.startswith(("Desktop/", "installer/", "patch-notes/")) for path in paths
    )
    return {
        "test": shared_build or validate_workflow or core or any(path.startswith("Tests/") for path in paths),
        "release-tool": shared_build or validate_workflow or core or any(path.startswith("ReleaseTool/") for path in paths),
        "installer": delivery or validate_workflow,
        "release-inputs": delivery,
    }


if __name__ == "__main__":
    paths = changed_paths(os.environ.get("CHANGE_BASE", ""))
    write_plan(plan_for(paths, os.environ.get("GITHUB_EVENT_NAME") == "pull_request"))
