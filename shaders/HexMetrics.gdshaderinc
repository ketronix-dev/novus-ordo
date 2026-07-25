// Shared metrics for shaders. Texture tiling must be an integer multiple of
// TILING_SCALE so that world-position-based sampling repeats exactly once per
// chunk. Otherwise teleporting a chunk column on a wrapping map would visibly
// shift its texturing, and the east and west map edges would not line up.
// Keep these in sync with HexMetrics.cs.

const float OUTER_TO_INNER = 0.866025404;
const float OUTER_RADIUS = 10.0;
const float CHUNK_SIZE_X = 5.0;
const float TILING_SCALE = 1.0 / (CHUNK_SIZE_X * 2.0 * OUTER_RADIUS / OUTER_TO_INNER);
