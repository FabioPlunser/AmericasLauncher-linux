#!/usr/bin/env python3
"""Merges the newest release of the Windows launcher into this repository.

  tools/sync-from-windows.py                  the newest release (tag v*)
  tools/sync-from-windows.py --ref v3.5.5     that tag or commit
  tools/sync-from-windows.py --report out.md  also writes what happened as Markdown

.windows-sync holds the Windows commit merged last. Everything the Windows launcher changed since then under
src/AmericasLauncher and release-notes is merged into the files here (three-way, like git merge). A changed .xaml page
is merged into its Linux .axaml as well. Nothing is committed, and nothing from the Windows repository is run.

Files with a conflict keep both sides between <<<<<<< and >>>>>>> markers and are listed at the end.
Exit code: 0 merged or nothing to do, 3 merged with conflicts, 1 error.
"""
import argparse
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
UPSTREAM = "https://github.com/isaac-btw/AmericasLauncher"
STATE = ROOT / ".windows-sync"
WINDOWS, LINUX = "src/AmericasLauncher/", "src/AmericasLauncher.Linux/"
FOLDERS = [WINDOWS.rstrip("/"), "release-notes"]
# Written for each platform, so a change on Windows does not apply here.
SKIP = {WINDOWS + "global.json"}


def run(*cmd, stdin=None, ok=(0,)):
    done = subprocess.run(cmd, input=stdin, capture_output=True)
    if done.returncode not in ok:
        sys.exit(f"{' '.join(map(str, cmd))} failed:\n{done.stderr.decode(errors='replace')}")
    return done


class Windows:
    """A clone of the Windows repository."""

    def __init__(self, folder):
        self.folder = str(folder)

    def git(self, *args, **kw):
        return run("git", "-C", self.folder, *args, **kw)

    def text(self, *args):
        return self.git(*args).stdout.decode().strip()

    def file(self, commit, path):
        return self.git("show", f"{commit}:{path}").stdout


def newest_release(win):
    tags = [t for t in win.text("tag", "--list", "v*").split() if re.fullmatch(r"v\d+(\.\d+){1,3}", t)]
    if not tags:
        sys.exit("The Windows repository has no release tag.")
    return max(tags, key=lambda t: [int(n) for n in t[1:].split(".")])


def is_binary(data):
    return b"\0" in data[:8000]


def merge(ours, base, theirs):
    """Three-way merge of a text file. Returns the new content and the number of conflicts."""
    bom = b"\xef\xbb\xbf"
    had_bom, crlf = ours.startswith(bom), b"\r\n" in ours

    def plain(data):
        return data.removeprefix(bom).replace(b"\r\n", b"\n")

    with tempfile.TemporaryDirectory() as tmp:
        names = []
        for name, data in (("ours", ours), ("base", base), ("theirs", theirs)):
            path = os.path.join(tmp, name)
            Path(path).write_bytes(plain(data))
            names.append(path)
        # The exit code is the number of conflicts (at most 127); above that it is an error.
        done = run("git", "merge-file", "-p", "--diff3", "-L", "linux", "-L", "windows before", "-L", "windows now",
                   *names, ok=range(128))
    out = done.stdout
    if crlf:
        out = out.replace(b"\n", b"\r\n")
    return (bom if had_bom else b"") + out, done.returncode


def to_axaml(xaml):
    return run(sys.executable, "-I", str(ROOT / "tools/xaml2axaml.py"), stdin=xaml).stdout


class Sync:
    def __init__(self, win, base, target):
        self.win, self.base, self.target = win, base, target
        self.merged, self.conflicts, self.look = [], [], []

    def write(self, path, data):
        file = ROOT / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_bytes(data)

    def merge_into(self, path, base, theirs):
        file = ROOT / path
        ours = file.read_bytes()
        if ours == theirs:
            return
        if is_binary(ours) or is_binary(theirs):
            if ours == base:
                self.write(path, theirs)
                self.merged.append(path)
            else:
                self.look.append(f"`{path}`: a binary file changed on both sides, the Linux one was kept")
            return
        out, conflicts = merge(ours, base, theirs)
        self.write(path, out)
        if conflicts:
            self.conflicts.append((path, conflicts))
        else:
            self.merged.append(path)

    def one(self, status, path):
        file = ROOT / path
        base = b"" if status == "A" else self.win.file(self.base, path)
        theirs = b"" if status == "D" else self.win.file(self.target, path)
        if status == "D":
            if file.exists() and file.read_bytes() == base:
                file.unlink()
                self.merged.append(path + " (removed)")
            elif file.exists():
                self.look.append(f"`{path}` was removed on Windows, but it was changed here, so it was kept")
        elif file.exists():
            self.merge_into(path, base, theirs)
        elif status == "A":
            self.write(path, theirs)
            self.merged.append(path + " (new)")
        else:
            self.look.append(f"`{path}` changed on Windows, but this repository does not have it")

        if path.startswith(WINDOWS) and path.endswith(".xaml"):
            self.page(status, path, base, theirs)

    def page(self, status, path, base, theirs):
        page = LINUX + path.removeprefix(WINDOWS)[:-len(".xaml")] + ".axaml"
        if status == "D":
            if (ROOT / page).exists():
                self.look.append(f"`{page}`: its Windows page was removed")
        elif (ROOT / page).exists():
            self.merge_into(page, to_axaml(base) if base else b"", to_axaml(theirs))
        else:
            self.write(page, to_axaml(theirs))
            self.look.append(f"`{page}` is a new page, converted by a script: check it")

    def all(self):
        diff = self.win.git("diff", "--raw", "--no-renames", "--no-abbrev", "-z", self.base, self.target, "--", *FOLDERS)
        parts = diff.stdout.decode().split("\0")
        for info, path in zip(parts[::2], parts[1::2]):
            _, mode, _, _, status = info.split()
            if path in SKIP:
                continue
            if mode in ("120000", "160000"):
                self.look.append(f"`{path}` is a link or a submodule and was left out")
                continue
            self.one("M" if status == "T" else status[0], path)

    def report(self, name):
        lines = [f"Merges the Windows launcher {name} "
                 f"([what changed there]({UPSTREAM}/compare/{self.base}...{self.target})).", "",
                 f"{len(self.merged)} files merged without a conflict."]
        if self.conflicts:
            lines += ["", f"### Conflicts: {sum(n for _, n in self.conflicts)} in {len(self.conflicts)} files", "",
                      "Both sides are in the file, between `<<<<<<<` and `>>>>>>>`.", ""]
            lines += [f"- `{path}`: {n}" for path, n in self.conflicts]
        if self.look:
            lines += ["", "### Please look at", ""] + [f"- {text}" for text in self.look]
        return "\n".join(lines) + "\n"


def main():
    args = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    args.add_argument("--ref", help="tag or commit of the Windows launcher (default: its newest release)")
    args.add_argument("--source", help="an existing clone of the Windows repository (default: a fresh one)")
    args.add_argument("--report", help="write the summary to this file")
    args.add_argument("--check", action="store_true", help="only print the release to merge, or nothing")
    args = args.parse_args()

    base = next(line for line in STATE.read_text().split("\n") if line and not line.startswith("#")).strip()
    with tempfile.TemporaryDirectory() as tmp:
        if not args.source:
            run("git", "clone", "--quiet", "--no-checkout", UPSTREAM, tmp)
        win = Windows(args.source or tmp)
        name = args.ref or newest_release(win)
        target = win.text("rev-parse", "--verify", "--end-of-options", name + "^{commit}")
        if win.git("merge-base", "--is-ancestor", target, base, ok=(0, 1)).returncode == 0:
            if not args.check:
                print(f"Nothing to do: {name} is already merged.")
            return 0
        if args.check:
            print(name)
            return 0
        sync = Sync(win, base, target)
        sync.all()
    STATE.write_text(f"# Last Windows commit merged by tools/sync-from-windows.py\n{target}\n")
    report = sync.report(name)
    print(report)
    if args.report:
        Path(args.report).write_text(report)
    return 3 if sync.conflicts else 0


if __name__ == "__main__":
    sys.exit(main())
