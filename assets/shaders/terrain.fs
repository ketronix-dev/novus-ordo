// Blends up to three terrain textures per triangle. The cell weights are the
// splat map (barycentric weights); the terrain type and visibility of each
// blended cell come from the shared cell-data texture, so editing terrain
// never re-triangulates.
//
// Textures are sampled triplanar. A single top-down projection (world XZ)
// keeps UVs stable regardless of elevation, but smears the texels down every
// steep face; blending the three world-axis projections by the surface
// normal removes it.
//
// Drawn without back-face culling: Perturb can locally swap two adjacent
// edge vertices and fold a sliver of a fan face-down. With culling on, every
// such fold reads as a see-through slit in the ground; drawing both faces
// closes it, and the position-welded smooth normals still point up there.

in vec3 v_worldPos;
in vec3 v_normal;
in vec3 v_weights;
in vec4 v_cell0;
in vec4 v_cell1;
in vec4 v_cell2;
in vec4 v_resource;

// Terrain patterns: shade (0..1) per type, types 0-3 in u_terrain0's
// channels and type 4 in u_terrain1.r, tinted by u_terrainTints.
uniform sampler2D u_terrain0;
uniform sampler2D u_terrain1;
uniform vec3 u_terrainTints[5];
uniform sampler2D u_gridTex;
uniform int u_showGrid;
// Debug view: render the generator's per-cell scalar instead of terrain.
uniform int u_showMapData;

// Mountain shading. MountainRise lifts summits far above the elevation grid's
// own range, so altitude identifies a peak -- the splat weights cannot, since
// they still describe the flat cell the summit grew out of. Rock takes over
// the body, snow only the caps.
const float ROCK_START = 16.5;
const float ROCK_FULL = 21.0;
const vec3 MOUNTAIN_ROCK = vec3(0.1473, 0.1329, 0.1473); // sRGB (0.42, 0.40, 0.42)
// Sheer faces read darker than ledges, which gives a peak its legible shape.
const float CLIFF_DARKENING = 0.5;
// Summits reach ~42 and the plains sit at ~12: the tallest peaks are capped,
// the lesser ones stay bare rock.
const float SNOW_START = 21.2;
const float SNOW_FULL = 25.5;
const vec3 SNOW = vec3(0.8900, 0.9331, 1.0); // sRGB (0.95, 0.97, 1.0)
// Snow settles on ledges and gentle upper slopes and slides off anything
// steeper: 1 = level ground, 0 = a sheer face.
const float SNOW_SLOPE_MIN = 0.30;
const float SNOW_SLOPE_MAX = 0.62;

out vec4 fragColor;

float Shade01(vec2 uv, float layer) {
	int i = int(layer + 0.5);
	return i < 4 ? texture(u_terrain0, uv)[i] : texture(u_terrain1, uv).r;
}

vec3 TriplanarLayer(vec3 wp, float layer, vec3 axis_weights) {
	float s = 2.0 * TILING_SCALE;
	float n = Shade01(wp.zy * s, layer) * axis_weights.x
		+ Shade01(wp.xz * s, layer) * axis_weights.y
		+ Shade01(wp.xy * s, layer) * axis_weights.z;
	return u_terrainTints[clamp(int(layer + 0.5), 0, 4)] * (0.78 + 0.32 * n);
}

void main() {
	vec3 N = normalize(v_normal);
	// Sharpened blend weights: each face stays dominated by its own
	// projection, cross-fading only in a narrow band around 45 degrees.
	vec3 axis_weights = pow(abs(N), vec3(4.0));
	axis_weights /= axis_weights.x + axis_weights.y + axis_weights.z;

	vec3 visibility = mix(vec3(0.25), vec3(1.0), vec3(v_cell0.x, v_cell1.x, v_cell2.x));
	vec3 c =
		TriplanarLayer(v_worldPos, v_cell0.w, axis_weights) * v_weights.r * visibility.x +
		TriplanarLayer(v_worldPos, v_cell1.w, axis_weights) * v_weights.g * visibility.y +
		TriplanarLayer(v_worldPos, v_cell2.w, axis_weights) * v_weights.b * visibility.z;

	float vis = dot(visibility, v_weights);
	float up = N.y;

	float rocky = smoothstep(ROCK_START, ROCK_FULL, v_worldPos.y);
	vec3 rock = MOUNTAIN_ROCK * mix(1.0 - CLIFF_DARKENING, 1.0, clamp(up, 0.0, 1.0));
	c = mix(c, rock * vis, rocky);

	float snow_height = smoothstep(SNOW_START, SNOW_FULL, v_worldPos.y);
	float snow_face = smoothstep(SNOW_SLOPE_MIN, SNOW_SLOPE_MAX, up);
	c = mix(c, SNOW * vis, snow_height * snow_face);

	vec3 grid = vec3(1.0);
	if (u_showGrid != 0) {
		vec2 grid_uv = v_worldPos.xz;
		grid_uv.x *= 1.0 / (4.0 * 8.66025404);
		grid_uv.y *= 1.0 / (2.0 * 15.0);
		// The grid image is authored in sRGB.
		grid = pow(texture(u_gridTex, grid_uv).rgb, vec3(2.2));
	}

	float explored = v_cell0.y * v_weights.r + v_cell1.y * v_weights.g + v_cell2.y * v_weights.b;
	if (u_showMapData != 0) {
		c = vec3(v_cell0.z * v_weights.r + v_cell1.z * v_weights.g + v_cell2.z * v_weights.b);
	}

	// Unexplored: no albedo, no light, emit the background colour so the cell
	// is indistinguishable from empty space.
	vec3 albedo = c * grid * explored;
	vec3 color = Shade(albedo, N, v_worldPos, 0.5 * explored, 0.9, explored);
	fragColor = vec4(ResourceView(color, v_resource * explored) + u_background * (1.0 - explored), 1.0);
}
