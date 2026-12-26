"""Audit the embedded Slog lexicons and compare binary-search probe counts."""
import gzip
import struct
from pathlib import Path

DATA = Path(__file__).resolve().parents[1] / "src" / "KeyFlow" / "Data"


def search(words, query, lo, hi):
    probes = 0
    while lo < hi:
        mid = (lo + hi - 1) // 2
        probes += 1
        if words[mid] == query:
            return True, probes
        if words[mid] < query:
            lo = mid + 1
        else:
            hi = mid
    return False, probes


def audit(language):
    with gzip.open(DATA / f"{language}.words.gz") as stream:
        count, size = struct.unpack("<ii", stream.read(8))
        data = stream.read()
    words = data.split(b"\n")
    if len(data) != size or words.pop() != b"" or len(words) != count:
        raise ValueError(f"{language}: invalid dictionary header or terminator")
    del data
    ranges = {}
    last = None
    for i, word in enumerate(words):
        if not word or b"\0" in word or (i and word <= words[i - 1]):
            raise ValueError(f"{language}: invalid order or form at {i}")
        prefix = word[:4].ljust(4, b"\0")
        if prefix != last:
            if prefix in ranges:
                raise ValueError(f"{language}: non-contiguous prefix")
            ranges[prefix] = [i, i + 1]
            last = prefix
        else:
            ranges[prefix][1] = i + 1
    old = new = total = 0
    for word in words[::31]:
        for query in (word, word + b"~", b"~" + word):
            bounds = ranges.get(query[:4].ljust(4, b"\0"), (0, 0))
            before, a = search(words, query, 0, count)
            after, b = search(words, query, *bounds)
            if before != after or before != (query == word):
                raise ValueError(f"{language}: mismatch for {query!r}")
            old += a
            new += b
            total += 1
    print(f"{language}: {count} words, {len(ranges)} ranges, {total} queries, "
          f"mean comparisons {old / total:.2f} -> {new / total:.2f}")


if __name__ == "__main__":
    for lang in ("en", "ru"):
        audit(lang)
