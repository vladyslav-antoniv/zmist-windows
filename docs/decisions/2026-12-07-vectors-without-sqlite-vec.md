# Vectors without sqlite-vec

The Mac stores chunk vectors in a sqlite-vec `vec0` table (`chunk_vectors`)
and asks it for the nearest ones. On Windows the vectors are kept in a plain
SQLite table and the nearest ones are found in managed code.

**Chosen:** `chunk_vectors(chunk_id INTEGER PRIMARY KEY, embedding BLOB NOT NULL)`,
768 little-endian `float32` values per row, and an exact search: cosine
distance to every vector of the files in scope, smallest first. Everything
else in the schema is the Mac's, including the trigger that deletes a
chunk's vector with the chunk.

| Option | For | Against |
|--------|-----|---------|
| Plain table + managed exact search (chosen) | No native DLL; the same code runs on x64, arm64 and in the macOS test job; exact, like `vec0` (which also compares with every vector); filtering by file happens before the comparison, not after | `chunk_vectors` differs from the Mac schema; cost grows linearly with chunks |
| sqlite-vec `vec0.dll` | Same schema as the Mac | The project publishes no Windows arm64 build (release v0.1.9 has `windows-x86_64` only); we would build and ship a native DLL per architecture and load it as an extension, untestable on the macOS job |

**Size check.** 1,200 pages ≈ 3,000 chunks × 768 floats ≈ 9 MB; one pass of
dot products over that is a few milliseconds on one core, inside the 20–50 ms
the Mac spec gives local search (1.0 spec §4.1 «Quick answer»).

The golden schema test compares every table with the Mac schema except
`chunk_vectors`, which it compares with the definition above.
