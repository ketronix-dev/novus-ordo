// Blends up to three terrain textures per triangle. The cell weights are the
// splat map (barycentric weights); the terrain type and visibility of each
// blended cell come from the shared cell-data texture, so editing terrain
// never re-triangulates.
//
// Textures are sampled triplanar. A single top-down projection (world XZ)
// keeps UVs stable regardless of elevation, but smears the texels down every
// steep face; blending the three world-axis projections by the surface
// normal removes it.

in vec3 v_worldPos;
in vec3 v_normal;
in vec3 v_weights;
in float v_bank;
in vec4 v_cell0;
in vec4 v_cell1;
in vec4 v_cell2;
in vec4 v_resource;

// Terrain patterns: shade (0..1) per type, types 0-3 in u_terrain0's
// channels and type 4 in u_terrain1.r, tinted by u_terrainTints.
uniform sampler2D u_terrain0;
uniform sampler2D u_terrain1;
uniform sampler2D u_noise;
uniform vec3 u_terrainTints[5];
uniform sampler2D u_gridTex;
uniform int u_showGrid;
// Debug view: render the generator's per-cell scalar instead of terrain.

// Mountain shading. MountainRise lifts summits far above the elevation grid's
// own range, so altitude identifies a peak -- the splat weights cannot, since
// they still describe the flat cell the summit grew out of. Rock takes over
// the body, snow only the caps.
const float ROCK_START = 16.5;
const float ROCK_FULL = 21.0;
const vec3 MOUNTAIN_ROCK = vec3(0.143, 0.139, 0.137);
// Sheer faces read darker than ledges, which gives a peak its legible shape.
const float CLIFF_DARKENING = 0.5;
// Summits reach ~42 and the plains sit at ~12: the tallest peaks are capped,
// the lesser ones stay bare rock.
const float SNOW_START = 22.0;
const float SNOW_FULL = 26.5;
const vec3 SNOW = vec3(0.8900, 0.9331, 1.0); // sRGB (0.95, 0.97, 1.0)
// Snow settles on ledges and gentle upper slopes and slides off anything
// steeper: 1 = level ground, 0 = a sheer face.
const float SNOW_SLOPE_MIN = 0.48;
const float SNOW_SLOPE_MAX = 0.83;

// Per terrain type (sand, grass, swamp, stone, snow): GGX roughness, so wet mud
// and snow catch a sheen the dry ground doesn't, and the strength of the
// small-scale relief (DetailNormal) lit by the sun.
// Picked by comparisons, not by indexing an array: a dynamically indexed
// constant array cost the terrain pass 1.5 ms on an integrated Radeon.
float PerType(int t, float sand, float grass, float swamp, float stone, float snow) {
	return t == 0 ? sand : t == 1 ? grass : t == 2 ? swamp : t == 3 ? stone : snow;
}
float Roughness(int t) { return PerType(t, 0.85, 0.93, 0.55, 0.78, 0.60); }
float Detail(int t) { return PerType(t, 1.5, 3.5, 2.0, 4.5, 1.0); }
const float ROCK_ROUGHNESS = 0.72, ROCK_DETAIL = 6.0;
const float SNOW_ROUGHNESS = 0.6, SNOW_DETAIL = 1.0;

// The noise's baked slopes (Renderer.CreateDetailSlope, from the water's ripple
// layer): tilting the normal by them gives the ground relief finer than the
// mesh -- tussocks, ruts, stones -- that the sun picks out. Faded out once a
// pixel covers more than ~0.4 world units so the far ground doesn't shimmer.
uniform sampler2D u_detailSlope; // rg: slope, signed; b: its scale / 4
uniform int u_detailOn; // 0 (--off detail): no relief, one roughness for all

vec3 DetailNormal(vec3 N, vec3 wp, float strength) {
	float footprint = max(length(dFdx(wp.xz)), length(dFdy(wp.xz)));
	float fade = 1.0 - smoothstep(0.2, 0.45, footprint);
	vec4 t = texture(u_detailSlope, wp.xz * (9.0 * TILING_SCALE));
	vec2 slope = (t.rg * 2.0 - 1.0) * (t.b * 4.0) * (strength * fade);
	return normalize(N - vec3(slope.x, 0.0, slope.y));
}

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
	float snow = 0.0;
	// Stretch fractures down the rock face. Use the same ledges for colour
	// and snow cover so the snowline catches on outcrops instead of a contour.
	vec2 uv = (v_worldPos.xz + v_worldPos.y * vec2(0.18, -0.12)) * (4.0 * TILING_SCALE);
	vec2 dx = dFdx(uv), dy = dFdy(uv);
	if (rocky > 0.0) {
		vec2 strata = textureGrad(u_noise, uv, dx, dy).rg - 0.5;
		float grain = textureGrad(u_noise, uv * 3.0, dx * 3.0, dy * 3.0).b - 0.5;
		float ledge = strata.r + 0.55 * grain;
		vec3 rock = MOUNTAIN_ROCK + vec3(0.09, 0.035, -0.03) * strata.g;
		rock *= (1.0 + 1.6 * ledge) * mix(1.0 - CLIFF_DARKENING, 1.0, clamp(up, 0.0, 1.0));
		c = mix(c, rock * vis, rocky);
		snow = smoothstep(SNOW_START, SNOW_FULL, v_worldPos.y + 9.0 * ledge)
		     * smoothstep(SNOW_SLOPE_MIN, SNOW_SLOPE_MAX, up + 0.65 * ledge);
		c = mix(c, SNOW * vis, snow);
	}

	// Damp earth follows the carved lip, broken up by the terrain's own grain.
	float bank = 0.0;
	if (v_bank > 0.35) {
		float grain = textureLod(u_terrain0, v_worldPos.xz * (8.0 * TILING_SCALE), 0.0).b;
		bank = smoothstep(0.62, 1.08, v_bank + (grain - 0.5) * 0.50);
		c = mix(c, vec3(0.140, 0.109, 0.060) * (0.55 + grain) * vis, bank * 0.62);
	}

	vec3 grid = vec3(1.0);
	if (u_showGrid != 0) {
		vec2 grid_uv = v_worldPos.xz;
		grid_uv.x *= 1.0 / (4.0 * 8.66025404);
		grid_uv.y *= 1.0 / (2.0 * 15.0);
		// The grid image is authored in sRGB.
		grid = pow(texture(u_gridTex, grid_uv).rgb, vec3(2.2));
	}

	float explored = v_cell0.y * v_weights.r + v_cell1.y * v_weights.g + v_cell2.y * v_weights.b;

	// Unexplored: no albedo, no light, emit the background colour so the cell
	// is indistinguishable from empty space.
	vec3 albedo = c * grid * explored;
	ivec3 types = clamp(ivec3(vec3(v_cell0.w, v_cell1.w, v_cell2.w) + 0.5), 0, 4);
	float roughness = dot(vec3(Roughness(types.x), Roughness(types.y), Roughness(types.z)), v_weights);
	float detail = dot(vec3(Detail(types.x), Detail(types.y), Detail(types.z)), v_weights);
	roughness = mix(roughness, ROCK_ROUGHNESS, rocky);
	detail = mix(detail, ROCK_DETAIL, rocky);
	roughness = mix(roughness, SNOW_ROUGHNESS, snow);
	roughness = mix(roughness, 0.58, bank);
	detail = mix(detail, SNOW_DETAIL, snow);
	if (u_detailOn == 0) {
		detail = 0.0;
		roughness = 0.9;
	}
	vec3 color = Shade(albedo, DetailNormal(N, v_worldPos, detail), v_worldPos, 0.5 * explored, roughness, explored);
	fragColor = vec4(ResourceView(color, v_resource * explored) + u_background * (1.0 - explored), 1.0);
}
