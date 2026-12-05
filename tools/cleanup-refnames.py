#!/usr/bin/env python3
# tools/cleanup-refnames.py NAMES CORPUS -- the reference check of tools/cleanup-disk.sh (task 274).
#
# Prints every NAMES line that `grep -oFh -f NAMES CORPUS` would print (one per match; the caller
# does `sort -u`), in seconds instead of > 10 min (BSD grep, 4,200 names x 6.7 MB).
# Same semantics as grep -oF: fixed strings, case-sensitive, matched within one line, scanned
# leftmost-longest and non-overlapping (after a match the scan resumes at its end). So a name that
# occurs ONLY inside a longer listed name's match is not printed -- exactly as grep did.
# Run with `python3 -I` (isolated: no cwd / user site imports).
import re
import sys


def main():
    names_path, corpus_path = sys.argv[1], sys.argv[2]
    with open(names_path, "rb") as f:
        names = [n for n in f.read().split(b"\n") if n]
    with open(corpus_path, "rb") as f:
        corpus = f.read()
    present = sorted(set(names))
    if not present:
        return
    # Trie -> regex. At each node the branches are tried before stopping, so the first match the
    # engine finds at a start position is the LONGEST listed name there (grep -o's leftmost-longest).
    trie = {}
    for n in present:
        node = trie
        for b in n:
            node = node.setdefault(b, {})
        node[None] = True

    def rx(node):
        branches = [re.escape(bytes([b])) + rx(child) for b, child in sorted(
            ((k, v) for k, v in node.items() if k is not None))]
        if not branches:
            return b""
        body = b"(?:" + b"|".join(branches) + b")"
        return body + b"?" if None in node else body

    pat = re.compile(rx(trie))
    out = sys.stdout.buffer
    # Names never contain "\n" (NAMES is line-split), so a match cannot span lines: one pass over the
    # whole corpus equals grep's per-line scan.
    for m in pat.finditer(corpus):
        out.write(m.group(0) + b"\n")


if __name__ == "__main__":
    main()
