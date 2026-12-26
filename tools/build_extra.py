"""Build exact-match supplemental dictionaries. Run from repository root with dist inputs."""
import gzip
import itertools
import re
import struct
import zipfile
from pathlib import Path

DATA = Path("src/KeyFlow/Data")
SRC = Path("dist")


def russian():
    from dawg_python import RecordDAWG
    d = RecordDAWG(">HH").load(str(SRC / "lex-tools/pymorphy3_dicts_ru/data/words.dawg"))
    for word, _ in itertools.groupby(d.iterkeys()):
        yield word


def english():
    words = set()
    for country in ("CA", "AU"):
        words.update((SRC / f"{country}.txt").read_text(encoding="utf8").lower().splitlines())
    with zipfile.ZipFile(SRC / "wordnet.zip") as archive:
        for kind in ("noun", "verb", "adj", "adv"):
            for line in archive.read("wordnet/index." + kind).decode("ascii").splitlines():
                if not line.startswith(" "):
                    words.add(line.split()[0])
        license_text = "\n".join(s.rstrip() for s in archive.read("wordnet/LICENSE").decode("ascii").splitlines())
        if license_text.strip() not in Path("NOTICE.txt").read_text(encoding="utf8"):
            raise ValueError("Missing WordNet notice")
    return sorted(words)


def build(lang, source):
    pattern = re.compile("[а-яё]+(?:-[а-яё]+)*" if lang == "ru" else "[a-z]+(?:[-'][a-z]+)*")
    with (gzip.open(DATA / "en.typos.gz") if lang == "en" else (DATA / "ru-typos.tsv").open("rb")) as f:
        typos = {row.split(b"\t")[0] for row in f}
    # Minimize a sorted trie bottom-up. Each node is a terminal flag, edge count
    # and sorted (UTF-8 byte, 24-bit child offset) pairs in a shared uint array.
    registry, cells, stack = {}, [], [[0]]
    previous = b""
    count = 0

    def close(depth):
        while len(stack) > depth + 1:
            node = tuple(stack.pop())
            if node not in registry:
                registry[node] = len(cells)
                cells.append((len(node) - 1) * 2 + node[0])
                cells.extend(node[1:])
            stack[-1].append((previous[len(stack) - 1] << 24) | registry[node])

    with gzip.open(DATA / f"{lang}.words.gz") as base:
        base.read(8)
        entry = base.readline()
        for word in source:
            if not (5 <= len(word) <= 48 and pattern.fullmatch(word)):
                continue
            key = word.encode()
            while entry and entry < key:
                entry = base.readline()
            if key + b"\n" == entry or key in typos or previous == key:
                continue
            if key < previous:
                raise ValueError(f"Unsorted input {key!r}")
            common = 0
            while common < len(previous) and previous[common] == key[common]:
                common += 1
            close(common)
            stack.extend([0] for _ in range(len(key) - common))
            stack[-1][0] = 1
            previous = key
            count += 1
    close(0)
    root = len(cells)
    cells.extend([2 * (len(stack[0]) - 1), *stack[0][1:]])
    if len(cells) >= 1 << 24 or count < 1000:
        raise ValueError((len(cells), count))
    data = struct.pack("<III", count, root, len(cells)) + struct.pack(f"<{len(cells)}I", *cells)
    (DATA / f"{lang}.extra.gz").write_bytes(gzip.compress(data, compresslevel=6, mtime=0))
    print(lang, count, "additional forms,", len(data), "bytes decoded")


if __name__ == "__main__":
    build("en", english())
    build("ru", russian())
