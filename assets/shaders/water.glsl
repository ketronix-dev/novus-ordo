// Shared water helpers: wave normals, crests, shoreline foam, depth-contact
// foam, caustics and river flow.
//
// Every distance here is in world units, and the sea in this project is only
// about 1.5 units thick. Constants tuned for a metre-scale ocean silently
// degenerate at that size: a foam band wider than the water is deep covers the
// entire sea rather than hugging the coast.


// --- Inputs every water surface shares --------------------------------------

in vec3 v_worldPos;
in vec3 v_normal;
in vec3 v_weights;
in vec2 v_uv;
in vec2 v_uv2;
in vec4 v_cell0;
in vec4 v_cell1;
in vec4 v_cell2;
in float v_viewDepth;
in vec4 v_resource;
in float v_swamp;

uniform sampler2D u_noise;
// WaveNormal's finite differences of u_noise, baked per wave layer
// (HexMetrics.BuildWaveSlopeData): A = layers 1 and 2, B = layer 3 and the ripple.
uniform sampler2D u_waveSlopeA;
uniform sampler2D u_waveSlopeB;
// The opaque scene behind the water (linear HDR, mipmapped) and its raw depth.
uniform sampler2D u_sceneColor;
uniform sampler2D u_sceneDepth;
uniform vec2 u_screenSize;
// Quality profile (Renderer.WaterQuality): 0 low (sky reflection, no caustics),
// 1 medium (a shorter reflection march), 2 high.
uniform int u_waterQuality;

out vec4 fragColor;

const float CHUNK_WIDTH = CHUNK_SIZE_X * 2.0 * OUTER_RADIUS * OUTER_TO_INNER;

// --- Standing water material -------------------------------------------------
//
// Sea, shore, estuary and the river's mouth end draw one body of standing
// water and meet along shared mesh edges, so they read their constants from
// here: any difference between two of them shows as a seam on the edge.
struct WaterMaterial {
	vec3 shallow;
	// Still dark, but not near-black: with the map's water only ever one
	// elevation step deep, near-black turned every pond into an ink blot.
	vec3 deep;
	vec3 foam;
	// Water thickness over which the deep colour is reached. A generated map's
	// water is exactly one step -- 1.5 world units -- deep everywhere; 3.0 lands
	// that near 40%, so the seabed reads through and hand-painted deeper water
	// still sinks to the deep colour.
	float depthFade;
	float waveStrength;
	float refraction;
	// How thin the water has to get before geometry breaking the surface grows
	// a contact ring.
	float foamDistance;
	float causticStrength;
	// Floor on absorption (0.10 = transparent shallow water revealing seabed).
	float minAbsorption;
	// Extra water, in world units, the open sea is given far from land
	// (Offshore()): every generated sea cell is one step deep, the coast's
	// too, so without it the open ocean shows its floor like a beach does.
	float shelf;
};

const WaterMaterial SEA = WaterMaterial(
	vec3(0.0134, 0.2330, 0.3185), // sRGB (0.12, 0.52, 0.60)
	vec3(0.0039, 0.0397, 0.1473), // sRGB (0.05, 0.22, 0.42)
	vec3(0.9114, 0.9551, 1.0),    // sRGB (0.96, 0.98, 1.0)
	3.0, 0.45, 0.014, 0.26, 0.2, 0.10, 9.0);

// A lake: freshwater standing above the sea, calmer and clearer, a step
// greener. Same depth fade, foam and contact distance as the sea, since a
// generated lake is as deep as the sea and meets the land the same way.
const WaterMaterial LAKE = WaterMaterial(
	vec3(0.0220, 0.2738, 0.2957), // sRGB (0.16, 0.56, 0.58)
	vec3(0.0039, 0.0637, 0.1329), // sRGB (0.05, 0.28, 0.40)
	vec3(0.9114, 0.9551, 1.0),
	3.0, 0.25, 0.010, 0.26, 0.25, 0.08, 0.0);

// Peat darkens even a shallow pool. No breaking surf or focused light on the bed.
const WaterMaterial SWAMP = WaterMaterial(
	vec3(0.150, 0.164, 0.047),
	vec3(0.018, 0.062, 0.040),
	vec3(0.145, 0.184, 0.045),
	1.05, 0.11, 0.003, 0.0, 0.0, 0.42, 0.0);

// Water surface height of the sea (HexGrid.SeaSurfaceY).
uniform float u_seaSurfaceY;

WaterMaterial MixMaterial(WaterMaterial a, WaterMaterial b, float t) {
	return WaterMaterial(
		mix(a.shallow, b.shallow, t), mix(a.deep, b.deep, t), mix(a.foam, b.foam, t),
		mix(a.depthFade, b.depthFade, t), mix(a.waveStrength, b.waveStrength, t),
		mix(a.refraction, b.refraction, t), mix(a.foamDistance, b.foamDistance, t),
		mix(a.causticStrength, b.causticStrength, t), mix(a.minAbsorption, b.minAbsorption, t),
		mix(a.shelf, b.shelf, t));
}

// How far above its mean the long waves lift the surface here, about -0.3..0.6;
// set by OceanSurfaceNormal on the sea (0 on lakes) for SeaScatter's crests.
float g_seaCrest = 0.0;
float g_swamp = 0.0;

// Swamps use the calm freshwater model even when painted at sea level.
float LakeFactor() {
	return max(g_swamp, smoothstep(1.0, 2.0, v_worldPos.y - u_seaSurfaceY));
}

// Distance from land (HexGrid.OffshoreData, world units), and the rect it covers.
uniform sampler2D u_offshore;
uniform vec4 u_offshoreRect;

// 0 along the coast, 1 on the open sea from about three cells out; 0 on lakes.
// Read by world position, so every water mesh agrees on a shared edge.
float Offshore() {
	float d = texture(u_offshore, (v_worldPos.xz - u_offshoreRect.xy) / u_offshoreRect.zw).r;
	return smoothstep(4.0, 55.0, d) * (1.0 - LakeFactor());
}

// Height distinguishes lake from sea; a flooded mud bed takes priority over both.
WaterMaterial StandingWater(float swamp) {
	g_swamp = swamp;
	WaterMaterial water = MixMaterial(SEA, LAKE, LakeFactor());
	return MixMaterial(water, SWAMP, swamp);
}

// --- Stylisation ------------------------------------------------------------
//
// Low-poly water gets its look from the *surface*, not from the palette: the
// swell breaks into flat facets that catch the light in slabs, while the colour
// underneath stays a smooth shallow-to-deep gradient.
//
// Banding the colour as well was tried and removed. The depth it would band is
// measured along the view ray, so the steps slid across the surface as the
// camera turned, which read as blue blotches drifting over the water.

// View-space depth of whatever is already drawn behind a screen position. The
// sampler is a parameter rather than a global so every water surface can share
// one definition of "how thick is the water here". The depth texture holds the
// raw [0, 1] window depth, which OpenGL maps to NDC as raw * 2 - 1.
float SceneDepthAt(sampler2D depthTex, vec2 uv, mat4 invProjection) {
	float raw = texture(depthTex, uv).r;
	vec4 view = invProjection * vec4(uv * 2.0 - 1.0, raw * 2.0 - 1.0, 1.0);
	return -(view.z / view.w);
}

// World-space position of whatever is already drawn behind a screen position.
//
// Needed because SceneDepthAt measures along the view ray, and the water's
// colour must not. A ray entering at a grazing angle crosses far more water
// than one looking straight down, so shading from the ray length makes the
// depth tint slide around as the camera turns. Taking the vertical drop from
// this position instead gives a thickness that belongs to the world.
vec3 SceneWorldPosAt(sampler2D depthTex, vec2 uv, mat4 invProjection, mat4 invView) {
	float raw = texture(depthTex, uv).r;
	vec4 view = invProjection * vec4(uv * 2.0 - 1.0, raw * 2.0 - 1.0, 1.0);
	view.xyz /= view.w;
	return (invView * vec4(view.xyz, 1.0)).xyz;
}

// Sunlight plus sky light reaching the water column. Taken on a level surface
// on purpose: the ripples tilt the reflection and the glint, not the light the
// water body scatters, so the body no longer darkens and brightens with every
// wavelet like a lit sheet of plastic.
vec3 WaterIncident() {
	return u_lightColor * max(u_lightDir.y, 0.0) * SunShadow(v_worldPos, vec3(0.0, 1.0, 0.0)) + u_ambient;
}

// Colour of the bed seen through the water. Thin water barely tints it --
// shallows show clean sand -- and it sinks towards the water's own tint as the
// column thickens, the way red then green drop out of real water with depth.
vec3 WaterTransmittance(vec3 tint, float absorbed) {
	return pow(max(tint, vec3(1e-3)), vec3(absorbed * 1.8));
}

// The one way standing water turns a bed colour and an absorption into a
// surface colour.
//
// Four meshes draw the same body of standing water and meet along shared edges:
// Water (open sea), WaterShore (the beach strip), Estuary (a river mouth's fan),
// and River's mouth quads, which lie on top of the estuary and dissolve into it.
// Any difference in how two of them shade the *same* water at the *same* depth
// traces their shared edge as a visible band -- which is why this lives here and
// not as a hand-copied expression in each file. It had drifted into two
// structurally different formulas: this one, and a plain lerp that kept 82% of
// the shallow colour even in clear water, which drew every river mouth as a pale
// polygon sitting on top of the sea.
//
// Beer-Lambert in spirit: what reaches the eye from the bed is the bed's own
// light tinted by the water it climbed through, and what replaces it as the
// column thickens is the water's own scattered colour.
//
// The sea (not lakes) absorbs per channel instead, after Clearwater (Lumaris,
// MIT): red goes first, then blue, then green, so the bed fades through
// turquoise in the shallows while the open sea, given its shelf depth, closes
// over into the deep colour. Its coefficients are per metre; a world unit is
// taken as 1.5 m and the light crosses the column twice.
vec3 SeaBody(vec3 bed, vec3 shallow, vec3 deep, float absorbed) {
	vec3 tint = mix(shallow, deep, absorbed);
	if (g_swamp > 0.0) {
		// Rafts of duckweed collect in the shallows. Both the open pool and
		// the shore sample the same slowly drifting patches in world space.
		vec2 p = (v_worldPos.xz + u_time * vec2(0.024, -0.036)) / CHUNK_WIDTH;
		vec2 pools = texture(u_noise, p).bg;
		float mat = mix(pools.x, texture(u_noise, p * 4.0).r, 0.53);
		vec2 flecks = texture(u_noise, p * 27.0 + pools * 0.18).gb;
		float cover = smoothstep(0.62, 0.69, mat + (flecks.x - 0.5) * 0.52 + (1.0 - absorbed) * 0.5);
		vec3 leaves = mix(vec3(0.081, 0.130, 0.023), vec3(0.310, 0.366, 0.058), flecks.y);
		tint *= 1.0 + (pools.y - 0.5) * g_swamp;
		tint = mix(tint, leaves, cover * g_swamp);
	}
	vec3 lake = mix(bed * WaterTransmittance(tint, absorbed), tint * WaterIncident(), absorbed);
	float lakeness = LakeFactor();
	if (lakeness >= 1.0) {
		return lake; // exactly as before for lakes; mix() at 1 may round
	}
	const vec3 SIG_T = vec3(0.40, 0.074, 0.088) + vec3(0.028, 0.052, 0.068);
	float column = -log(max(1.0 - absorbed, 1e-3)) * 3.0; // the column `absorbed` stands for
	vec3 through = exp(-SIG_T * column * 3.0);
	vec3 sea = bed * through + tint * WaterIncident() * (1.0 - through);
	return mix(sea, lake, lakeness);
}

// Schlick: near-transparent looking straight down, near-mirror at a grazing
// angle. Shared for the same reason as SeaBody -- two meshes reflecting the sky
// on different curves step against each other along the edge they share.
float SeaFresnel(vec3 normal, vec3 view) {
	// Scaled below physical: at full strength the sky glare washed the sea out.
	// The sea, darker since its shelf depth, takes nearly the physical amount.
	float REFLECTION = mix(mix(0.9, 0.55, LakeFactor()), 0.95, g_swamp);
	return REFLECTION * (0.02 + 0.98 * pow(1.0 - clamp(dot(normal, view), 0.0, 1.0), 5.0));
}

// Sky seen in a reflected direction: the real background colour overhead,
// paling toward the horizon where the eye looks the long way through the air.
vec3 SkyRadiance(vec3 dir) {
	float up = clamp(dir.y, 0.0, 1.0);
	vec3 horizon = mix(u_background, vec3(1.0), 0.15);
	return mix(horizon, u_background, pow(up, 0.5));
}

// What a water surface reflects: the opaque scene where a reflected ray finds
// it on screen, the sky everywhere else.
//
// Screen-space marching against the depth copy taken before any water was
// drawn, so shores, mountains and the map frame mirror in the water but water
// never reflects water. The ray starts at the surface and takes geometrically
// growing steps: fine near the waterline, where a mismatch is most visible,
// coarse far away. A hit is refined by bisection, then faded out near the
// screen edges and toward the end of the march, where the screen has no data
// and an abrupt cut-off would show as a hard line in the water.
vec3 SeaReflection(vec3 worldNormal, vec3 worldView) {
	vec3 dir = reflect(-worldView, worldNormal);
	vec3 sky = SkyRadiance(dir);
	// The march is the water's dearest term (~0.45 ms of a 1.9 ms water pass), and
	// the strategic camera mostly looks down steeply, where SeaFresnel lets ~1% of
	// the reflection through and the sky alone looks the same. Fade the march in
	// with that weight and skip it below the ramp. The weight comes from the
	// surface alone, so every water mesh skips at the same places.
	float weight = smoothstep(0.02, 0.04, SeaFresnel(worldNormal, worldView));
	if (dir.y <= 0.0 || weight <= 0.0 || u_waterQuality == 0) {
		return sky;
	}
	// Medium marches 12 coarser steps (growing 1.4x, reaching about as far) with
	// 3 bisections instead of 20 and 5.
	bool medium = u_waterQuality == 1;
	int STEPS = medium ? 12 : 20;
	float stepLen = 0.6;
	float t = 0.3;
	float prevT = 0.0;
	for (int i = 0; i < STEPS; i++) {
		vec3 p = v_worldPos + dir * t;
		vec4 clip = u_viewProj * vec4(p, 1.0);
		if (clip.w <= 0.0) {
			break;
		}
		vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
		if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) {
			break;
		}
		float behind = clip.w - SceneDepthAt(u_sceneDepth, uv, u_invProj);
		if (behind > 0.0 && behind < stepLen * 2.0 + 0.5) {
			// Bisect between the last step in front and this one behind.
			float lo = prevT, hi = t;
			for (int j = 0; j < (medium ? 3 : 5); j++) {
				float mid = 0.5 * (lo + hi);
				vec4 c = u_viewProj * vec4(v_worldPos + dir * mid, 1.0);
				vec2 u = c.xy / c.w * 0.5 + 0.5;
				if (c.w - SceneDepthAt(u_sceneDepth, u, u_invProj) > 0.0) {
					hi = mid;
				} else {
					lo = mid;
				}
			}
			vec4 c = u_viewProj * vec4(v_worldPos + dir * hi, 1.0);
			vec2 hitUV = c.xy / c.w * 0.5 + 0.5;
			vec2 edge = min(hitUV, 1.0 - hitUV);
			float fade = smoothstep(0.0, 0.08, min(edge.x, edge.y))
				* (1.0 - smoothstep(0.6, 1.0, float(i) / float(STEPS))) * weight;
			return mix(sky, textureLod(u_sceneColor, hitUV, 0.0).rgb, fade);
		}
		prevT = t;
		t += stepLen;
		stepLen *= medium ? 1.4 : 1.22;
	}
	return sky;
}

// Foam is a rough white surface, lit like the ground rather than glowing.
vec3 FoamLit(vec3 foam, vec3 worldNormal) {
	return foam * (u_lightColor * max(dot(worldNormal, u_lightDir), 0.0) + u_ambient);
}

// Optical translucency looking into the back of a wave: the light that entered
// the far side of the crest and scattered its way through. Dies off as the water
// thickens, because a deep column re-absorbs it before it can leave.
vec3 SeaScatter(vec3 shallow, vec3 normal, vec3 view, float absorbed) {
	const vec3 SUN = vec3(0.3, 0.8, 0.4);
	float toward = max(0.0, dot(view, -(normal + SUN * 0.4)));
	vec3 lake = shallow * 0.22 * pow(toward, 3.0) * (1.0 - absorbed * 0.6);
	// Sea crests: sunlight through the thin water at the top of a wave comes
	// out turquoise, most of all looking towards the sun (after Sea of
	// Thieves' wave scattering). Zero on lakes, whose g_seaCrest stays 0.
	const vec3 CREST = vec3(0.008, 0.060, 0.052);
	float against = pow(max(0.0, dot(view, -u_lightDir)), 4.0);
	return lake + CREST * WaterIncident() * max(g_seaCrest, 0.0) * (0.25 + 1.5 * against);
}

// Multi-octave height field. Three layers drifting on different headings, so the
// interference keeps moving instead of scrolling as one sheet.
float WaveHeight(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (2.5 * TILING_SCALE) + vec2(t * 0.025, t * 0.015);
	vec2 uv2 = worldXZ * (4.3 * TILING_SCALE) + vec2(-t * 0.018, t * 0.032);
	vec2 uv3 = worldXZ * (7.9 * TILING_SCALE) + vec2(t * 0.041, -t * 0.027);
	return texture(noiseTex, uv1).r * 0.55
		+ texture(noiseTex, uv2).g * 0.30
		+ texture(noiseTex, uv3).b * 0.15;
}

// Surface normal by central differences on that field, plus a fine ripple layer
// sampled at a much smaller step. The coarse layer gives the swell its shape;
// the fine one is what catches the light and makes the surface glitter instead
// of looking like tinted glass.
//
// The differences (taps 0.7 world units either side for the swell, 0.18 texture
// units for the ripple) come baked, one texel per layer instead of four; the
// steps and scales here must match HexMetrics.BuildWaveSlopeData.
vec3 WaveNormal(vec2 worldXZ, float t, float strength) {
	const float e = 0.7;
	// WaveHeight's three layers, with its weights and drift.
	vec2 uv1 = worldXZ * (2.5 * TILING_SCALE) + vec2(t * 0.025, t * 0.015);
	vec2 uv2 = worldXZ * (4.3 * TILING_SCALE) + vec2(-t * 0.018, t * 0.032);
	vec2 uv3 = worldXZ * (7.9 * TILING_SCALE) + vec2(t * 0.041, -t * 0.027);
	// Divided by the sample distance so `strength` means the same thing
	// regardless of how far apart the taps are.
	vec2 slope = (texture(u_waveSlopeA, uv1).rg * 0.55
		+ texture(u_waveSlopeA, uv2).ba * 0.30
		+ texture(u_waveSlopeB, uv3).rg * 0.15) / e;

	vec2 ripple_uv = worldXZ * (13.0 * TILING_SCALE) + vec2(t * 0.06, -t * 0.045);
	slope += texture(u_waveSlopeB, ripple_uv).ba * 2.5;

	return normalize(vec3(slope.x * strength, 1.0, slope.y * strength));
}

// Chop at the scale of a single facet.
//
// Deliberately not WaveHeight: TILING_SCALE puts that field's features tens of
// world units apart, so two corners one facet apart sample almost the same
// value and every pane comes out dead level. The facets need relief of their
// own, at their own scale, or the faceting is invisible.
float FacetHeight(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (33.0 * TILING_SCALE) + vec2(t * 0.030, t * 0.022);
	vec2 uv2 = worldXZ * (57.0 * TILING_SCALE) + vec2(-t * 0.026, t * 0.034);
	return texture(noiseTex, uv1).r * 0.65 + texture(noiseTex, uv2).g * 0.35;
}

// Flat-shaded triangle facets, the defining feature of low-poly water.
//
// The plane is cut into a grid of quads, each split along its diagonal, and the
// corners are lifted onto a height field. Every fragment then takes the normal
// of the whole triangle it lands in, so the surface reads as a mesh of flat
// panes rather than a smooth swell -- which is exactly what a triangulated
// low-poly water plane gives you, except the facet size is set by `cellSize`
// here instead of by however finely the water mesh happened to be cut.
//
// `relief` is the height of the chop in world units, and it is what controls how
// hard the panes catch the light. `swell` folds in the long wave so the facets
// still ride the large-scale shape rather than sitting on a flat sheet.
//
// `viewDepth` is distance from the camera. Once a facet is smaller than a pixel
// the normal flips between neighbouring pixels and the sea crawls with speckle,
// so the facets flatten out with distance. Nothing is lost: faceting is a
// silhouette-scale effect that cannot be resolved out there anyway.
vec3 FacetNormal(
	vec2 worldXZ, sampler2D noiseTex, float t,
	float cellSize, float relief, float swell, float viewDepth
) {
	// Rotate the grid off the world axes before cutting it up. Left aligned, the
	// panes line up with the map's X/Z and read as tidy rows of squares rather
	// than as an irregular mesh.
	const vec2 ROT = vec2(0.8660254, 0.5);   // 30 degrees
	vec2 spun = vec2(
		worldXZ.x * ROT.x - worldXZ.y * ROT.y,
		worldXZ.x * ROT.y + worldXZ.y * ROT.x);

	vec2 grid = spun / cellSize;
	vec2 base = floor(grid);
	vec2 frac = grid - base;

	// Lower-left or upper-right triangle of this quad.
	vec2 a = base;
	vec2 b = base + vec2(1.0, 0.0);
	vec2 c = base + vec2(0.0, 1.0);
	if (frac.x + frac.y >= 1.0) {
		a = base + vec2(1.0, 1.0);
	}

	// Corners in world units, not grid units: mixing grid-space x/z with
	// world-space height would make the facets steepen as cellSize shrinks.
	vec2 wa = a * cellSize;
	vec2 wb = b * cellSize;
	vec2 wc = c * cellSize;

	vec3 pa = vec3(wa.x, FacetHeight(wa, noiseTex, t) * relief
		+ WaveHeight(wa, noiseTex, t) * swell, wa.y);
	vec3 pb = vec3(wb.x, FacetHeight(wb, noiseTex, t) * relief
		+ WaveHeight(wb, noiseTex, t) * swell, wb.y);
	vec3 pc = vec3(wc.x, FacetHeight(wc, noiseTex, t) * relief
		+ WaveHeight(wc, noiseTex, t) * swell, wc.y);

	// The two triangles wind opposite ways, so one of them comes out pointing
	// into the water; flip it rather than special-casing the corner order.
	vec3 n = normalize(cross(pc - pa, pb - pa));
	n *= sign(n.y);

	// The corners were laid out in the spun frame, so the normal came back in it
	// too. Undo the rotation or every pane is lit as though it faced 30 degrees
	// away from where it actually does.
	n.xz = vec2(n.x * ROT.x + n.z * ROT.y, -n.x * ROT.y + n.z * ROT.x);

	float detail = 1.0 - smoothstep(70.0, 190.0, viewDepth);
	return normalize(mix(vec3(0.0, 1.0, 0.0), n, detail));
}

// Keep the softer, UV-driven fringe on lakes.
float LakeFoam(float shore, vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 noiseUV = worldXZ * (3.0 * TILING_SCALE) + vec2(t * 0.035, -t * 0.045);
	vec4 noise = texture(noiseTex, noiseUV);

	// Surge running up the beach, its phase broken up by noise so the lines
	// don't read as concentric rings.
	float surge = sin(shore * 9.0 - t * 1.6 + noise.r * 5.0) * 0.5 + 0.5;
	surge = smoothstep(0.40, 0.80, surge);

	// Lace of foam cells breaking up the outer edge of the surf, so the band
	// dissolves into the water instead of ending on a clean arc.
	//
	// Gated on the shore gradient alone, as this was, it fired anywhere in the
	// strip the noise happened to peak -- and at 3.0 * TILING_SCALE this noise's
	// features are around seven world units across, so that scattered big soft
	// white blobs across open shore water with no beach anywhere near them.
	// Confining it to the approach to the band, and sampling it finer, is what
	// its own description above always claimed it did.
	vec2 laceUV = worldXZ * (7.0 * TILING_SCALE) + vec2(-t * 0.03, t * 0.02);
	float lace_zone = smoothstep(0.46, 0.80, shore) * (1.0 - smoothstep(0.88, 1.0, shore));
	float lace = smoothstep(0.52, 0.80, texture(noiseTex, laceUV).g) * lace_zone;

	// The band has to hug the beach. Widening it to cover the whole shore strip
	// swallows small lakes whole -- a one-cell lake is *all* shore strip, so it
	// comes out as a solid white blob. The pale ring this used to leave between
	// the water and the surf is handled by min_absorption in the water shaders,
	// not by drowning the gap in foam.
	//
	// The ramp is deliberately long and the floor below deliberately low: a short
	// ramp at high opacity is what made the surf read as a hard painted rim
	// around the coast rather than as water losing itself in sand.
	float band = smoothstep(0.64, 0.97, shore);

	// Vary the band's strength *along* the coast. At a constant weight it traces
	// the waterline at one even opacity, which on this map means a crisp white
	// stroke around the outline of every hex -- the surf ends up reading as a
	// cartoon border drawn on the land rather than as water breaking against it.
	// Sampling on world position rather than on `shore` is what makes the
	// variation run along the shoreline instead of banding across it.
	vec2 alongUV = worldXZ * (1.7 * TILING_SCALE) + vec2(t * 0.011, -t * 0.014);
	float along = texture(noiseTex, alongUV).b;
	band *= 0.38 + 0.62 * smoothstep(0.28, 0.72, along);

	// The surge is capped too. Left at full weight while the band's own floor was
	// lowered, it became the brightest thing on the coast by itself: wherever its
	// sine peaked near the waterline it reached pure white, which put a crisp
	// bright ring back around every lake that the softened band had just removed.
	return clamp(max(band * 0.42, max(surge * band * 0.72, lace * 0.38)), 0.0, 1.0) * (1.0 - g_swamp);
}

// Foam where the water surface meets geometry poking through it. `foamDist` must
// stay well under the water's thickness or this covers the open sea too.
float DepthIntersectionFoam(
	float depthBelow, vec2 worldXZ, sampler2D noiseTex, float t, float foamDist
) {
	if (depthBelow <= 0.0 || depthBelow >= foamDist) {
		return 0.0;
	}
	float contact = 1.0 - depthBelow / foamDist;

	vec2 noiseUV = worldXZ * (3.4 * TILING_SCALE) + vec2(t * 0.04, t * 0.025);
	float noiseVal = texture(noiseTex, noiseUV).r;

	// Textured by noise so the contact line stays organic rather than tracing
	// the geometry exactly.
	float band = smoothstep(0.15, 0.70, contact + noiseVal * 0.30 - 0.15);
	return clamp(band, 0.0, 1.0);
}

// The bank can cut the shore strip well before uv.y reaches 1. Follow the
// actual waterline, using the unrefracted ray so ripples cannot drag the foam.
float ShoreFoam(float shore, float depthBelow, float foamDist) {
	float contact = DepthIntersectionFoam(depthBelow, v_worldPos.xz, u_noise, u_time, foamDist)
		* (1.0 - smoothstep(0.30, 0.75, shore));
	if (LakeFactor() >= 1.0) {
		return max(contact, LakeFoam(shore, v_worldPos.xz, u_noise, u_time));
	}
	float depth = depthBelow * (u_cameraPos.y - v_worldPos.y) / v_viewDepth;
	vec2 p = v_worldPos.xz / CHUNK_WIDTH;
	vec2 swell = texture(u_noise, p * 2.0 + vec2(0.009, -0.006) * u_time).rg;
	vec2 lace = texture(u_noise, p * 17.0 + vec2(-0.031, 0.043) * u_time).ba;
	// The crest travels towards shallower water, losing coherence along the bank.
	float phase = depth * 7.0 + u_time * 1.8 + swell.r * 8.0 + lace.x * 2.5;
	float crest = smoothstep(0.05, 0.98, sin(phase));
	float fringe = 1.0 - smoothstep(0.05, 0.38, depth);
	float wash = 1.0 - smoothstep(0.12, 0.85, depth + (lace.y - 0.5) * 0.60);
	float bubbles = smoothstep(0.32, 0.66, lace.x + (swell.g - 0.5) * 0.8);
	float foam = (0.30 * fringe + 0.55 * crest * wash) * (0.15 + 0.85 * bubbles);
	// Match the open-water contact term at the seam, then let the wash replace it.
	return mix(contact, foam * (1.0 - g_swamp), smoothstep(0.0, 0.22, shore));
}

// Reconstruct the refracted bed once for both absorption and focused sunlight.
vec3 WaterBed(vec2 uv, float depthBelow, float strength, out float thickness) {
	vec3 bed = SceneWorldPosAt(u_sceneDepth, uv, u_invProj, u_invView);
	thickness = max(0.0, v_worldPos.y - bed.y);
	vec3 color = textureLod(u_sceneColor, uv, 0.0).rgb;
	if (u_waterQuality == 0 || strength == 0.0 || depthBelow <= 0.02) {
		return color;
	}
	// Keep the diffuse light on lakes and upstream. Fade to the sea's
	// focused pattern only as a river actually levels out at its mouth.
	float marine = 1.0 - smoothstep(0.0, 0.75, abs(v_worldPos.y - u_seaSurfaceY));
	if (marine < 1.0) {
		vec2 a = v_worldPos.xz * (3.6 * TILING_SCALE) + u_time * vec2(0.035, 0.02);
		vec2 b = v_worldPos.xz * (4.1 * TILING_SCALE) + u_time * vec2(-0.028, 0.045);
		float light = smoothstep(0.34, 0.60, min(texture(u_noise, a).r, texture(u_noise, b).g));
		float diffuse = light * exp(-depthBelow * 0.8) * (1.0 - Offshore());
		if (marine == 0.0) {
			return color + diffuse * strength;
		}
		color += diffuse * (1.0 - marine) * strength;
	}

	// The open sea has a virtual shelf. Fade fine lines before they become
	// subpixel, and skip both noise taps where the floor is out of sight.
	float depth = thickness + SEA.shelf * Offshore();
	float detail = 1.0 - smoothstep(0.08, 0.23, v_viewDepth / u_screenSize.y);
	float focus = smoothstep(0.06, 0.50, depth) * (1.0 - smoothstep(1.2, 4.5, depth)) * detail;
	if (focus <= 0.0) {
		return color;
	}
	vec2 p = (bed.xz + u_lightDir.xz * thickness * 0.85) / CHUNK_WIDTH;
	// Boundaries where two of four drifting fields tie form a connected web.
	vec4 field = textureLod(u_noise, p * 6.0 + u_time * vec2(0.017, 0.011), 0.0)
		+ textureLod(u_noise, p * 9.0 + u_time * vec2(-0.013, 0.019), 0.0).gbra;
	vec2 hi = max(field.xy, field.zw), lo = min(field.xy, field.zw);
	float gap = max(hi.x, hi.y) - max(min(hi.x, hi.y), max(lo.x, lo.y));
	float web = 1.0 - smoothstep(0.0, 0.075, gap);
	return color * (1.0 + 1.6 * strength * web * marine * focus * SunShadow(bed, vec3(0.0, 1.0, 0.0)));
}

// River surface flow helper.
float River(vec2 riverUV, sampler2D noiseTex, float t) {
	vec2 uv1 = riverUV;
	uv1.x = uv1.x * 0.0625 + t * 0.005;
	uv1.y -= t * 0.38;
	vec4 noise1 = texture(noiseTex, uv1);

	vec2 uv2 = riverUV;
	uv2.x = uv2.x * 0.0625 - t * 0.0052;
	uv2.y -= t * 0.35;
	vec4 noise2 = texture(noiseTex, uv2);

	return noise1.x * noise2.w * 1.5;
}

// Continuous ocean surface detail shared by sea, shores, and estuaries.
// A few broad travelling swells give the reflection a readable direction while
// WaveNormal supplies the smaller, noise-driven ripples.
// Wind waves for the sea: twelve crests running mostly downwind, from 26 world
// units long down to 2.2, each at deep-water speed (omega = sqrt(g k), so long
// waves outrun short ones and the pattern never slides as one sheet). Crests
// are sharp and troughs broad (exp(sin - 1) profile). A wave shorter than about
// two pixels fades out, so the far sea doesn't alias; footprint is the world
// size of a pixel, from derivatives taken in uniform control flow.
vec2 WindWaveSlope(vec2 p, float t, float footprint) {
	const vec2 WIND = vec2(0.8209, 0.5711);
	const float G = 7.0;        // world units / s^2: a 10-unit wave takes ~3 s
	const float STEEP = 0.10;   // slope amplitude of each wave
	vec2 slope = vec2(0.0);
	g_seaCrest = 0.0;
	float lambda = 26.0;
	for (int i = 0; i < 12; i++) {
		float h = fract(sin(float(i) * 12.9898 + 4.1) * 43758.5453);
		// Spread +-40 degrees round the wind, alternating sides.
		float angle = (h * 0.7 + 0.1) * ((i & 1) == 0 ? 1.0 : -1.0);
		vec2 d = vec2(WIND.x * cos(angle) - WIND.y * sin(angle), WIND.x * sin(angle) + WIND.y * cos(angle));
		float k = 6.2831853 / lambda;
		float phase = k * dot(d, p) - sqrt(G * k) * t + h * 6.2831853;
		float fade = 1.0 - smoothstep(0.4, 0.9, k * footprint / 3.1415927);
		float profile = exp(sin(phase) - 1.0);
		// Short waves less steep: at full steepness their crossing crests drew a
		// lattice into the sun's glitter path.
		slope += d * (STEEP * sqrt(sqrt(lambda / 26.0)) * cos(phase) * profile * fade);
		g_seaCrest += (profile - 0.466) * fade * smoothstep(2.5, 5.0, lambda) * (1.0 - smoothstep(9.0, 16.0, lambda));
		lambda *= 0.8;
	}
	return slope;
}

// Lakes (and the sea before wind waves): the noise ripples plus two broad swells.
vec3 LakeSurfaceNormal(vec2 worldXZ, float t, float strength) {
	vec2 direction_a = normalize(vec2(0.82, 0.57));
	vec2 direction_b = normalize(vec2(-0.38, 0.92));
	float phase_a = dot(worldXZ, direction_a) * 0.34 - t * 0.72;
	float phase_b = dot(worldXZ, direction_b) * 0.21 - t * 0.43;
	vec2 swell_slope = direction_a * cos(phase_a) * 0.18
		+ direction_b * cos(phase_b) * 0.10;

	vec3 ripples = WaveNormal(worldXZ, t, strength);
	return normalize(vec3(ripples.x + swell_slope.x * strength,
		ripples.y, ripples.z + swell_slope.y * strength));
}

vec3 OceanSurfaceNormal(vec2 worldXZ, sampler2D noiseTex, float t, float strength) {
	float footprint = max(length(dFdx(worldXZ)), length(dFdy(worldXZ)));
	float lakeness = LakeFactor();
	vec3 lake = LakeSurfaceNormal(worldXZ, t * (1.0 - 0.75 * g_swamp), strength);
	if (lakeness >= 1.0) {
		return lake;
	}
	// The sea: wind waves, calmer in bays and along the coast, over the fine
	// ripple of the noise so the sines' interference never reads as a lattice.
	vec2 ripple_uv = worldXZ * (13.0 * TILING_SCALE) + vec2(t * 0.06, -t * 0.045);
	vec2 slope = WindWaveSlope(worldXZ, t, footprint) * mix(0.55, 1.0, Offshore())
		+ texture(u_waveSlopeA, worldXZ * (2.5 * TILING_SCALE) + vec2(t * 0.025, t * 0.015)).rg * (0.25 / 0.7)
		+ texture(u_waveSlopeB, ripple_uv).ba * 1.6
		// Capillary chop, three times finer, so the sun's reflection breaks into
		// sparkles up close instead of white patches; gone by mid zoom.
		+ texture(u_waveSlopeB, worldXZ * (39.0 * TILING_SCALE) + vec2(-t * 0.05, t * 0.07)).ba
			* (3.5 * (1.0 - smoothstep(0.15, 0.35, footprint)));
	vec3 sea = normalize(vec3(slope.x * strength, 1.0, slope.y * strength));
	g_seaCrest *= 1.0 - lakeness;
	return normalize(mix(sea, lake, lakeness));
}


vec2 ScreenUV() {
	return gl_FragCoord.xy / u_screenSize;
}

// Finish a water surface. `radiance` is already the light leaving it (lit
// body, reflection, foam); all that is added is the sun's glint off the
// rippled normal -- Shade with no albedo is exactly its specular lobe.
vec4 WaterOutput(vec3 radiance, vec3 n, float specular, float roughness, float alpha) {
	// Capped: a near-mirror GGX peak runs to hundreds, and Shade's Schlick term
	// reaches 1 looking toward the sun whatever `specular` is, so the sun glitter
	// burned white blotches into the sea.
	// Compressed softly so the sparkle keeps its shape instead of clipping flat.
	// The sea, darker and under wind, takes a brighter glitter path.
	float glintMax = mix(mix(0.85, 0.5, LakeFactor()), 0.16, g_swamp);
	vec3 glint = Shade(vec3(0.0), n, v_worldPos, specular, roughness, 1.0);
	return vec4(ResourceView(radiance + glint / (1.0 + glint) * glintMax, v_resource), alpha);
}
