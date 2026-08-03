// Shared water helpers: wave normals, crests, shoreline foam, depth-contact
// foam, caustics and river flow.
//
// Every distance here is in world units, and the sea in this project is only
// about 1.5 units thick. Constants tuned for a metre-scale ocean silently
// degenerate at that size: a foam band wider than the water is deep covers the
// entire sea rather than hugging the coast.

#include "res://shaders/HexMetrics.gdshaderinc"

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
// one definition of "how thick is the water here".
float SceneDepthAt(sampler2D depthTex, vec2 uv, mat4 invProjection) {
	float raw = texture(depthTex, uv).r;
	vec4 view = invProjection * vec4(vec3(uv * 2.0 - 1.0, raw), 1.0);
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
	vec4 view = invProjection * vec4(vec3(uv * 2.0 - 1.0, raw), 1.0);
	view.xyz /= view.w;
	return (invView * vec4(view.xyz, 1.0)).xyz;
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
vec3 WaveNormal(vec2 worldXZ, sampler2D noiseTex, float t, float strength) {
	float e = 0.7;
	float hL = WaveHeight(worldXZ - vec2(e, 0.0), noiseTex, t);
	float hR = WaveHeight(worldXZ + vec2(e, 0.0), noiseTex, t);
	float hD = WaveHeight(worldXZ - vec2(0.0, e), noiseTex, t);
	float hU = WaveHeight(worldXZ + vec2(0.0, e), noiseTex, t);
	// Divided by the sample distance so `strength` means the same thing
	// regardless of how far apart the taps are.
	vec2 slope = vec2(hL - hR, hD - hU) / e;

	float f = 0.18;
	vec2 ripple_uv = worldXZ * (13.0 * TILING_SCALE) + vec2(t * 0.06, -t * 0.045);
	float rL = texture(noiseTex, ripple_uv - vec2(f * TILING_SCALE, 0.0)).r;
	float rR = texture(noiseTex, ripple_uv + vec2(f * TILING_SCALE, 0.0)).r;
	float rD = texture(noiseTex, ripple_uv - vec2(0.0, f * TILING_SCALE)).r;
	float rU = texture(noiseTex, ripple_uv + vec2(0.0, f * TILING_SCALE)).r;
	slope += vec2(rL - rR, rD - rU) * 2.5;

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

// Crest mask for sparkle and whitecaps. Deliberately noise-only: driving this
// with a world-space sine, as an earlier version did, lays visible diagonal
// stripes across the whole sea.
float Waves(vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 uv1 = worldXZ * (3.1 * TILING_SCALE) + vec2(t * 0.05, t * 0.07);
	vec2 uv2 = worldXZ * (5.7 * TILING_SCALE) + vec2(-t * 0.06, t * 0.03);
	float crest = texture(noiseTex, uv1).b * 0.6 + texture(noiseTex, uv2).a * 0.4;
	return smoothstep(0.62, 0.80, crest);
}

// Coastal foam, driven by the shore gradient carried in the mesh UVs.
// `shore` is 1 at the beach and 0 out to sea.
float Foam(float shore, vec2 worldXZ, sampler2D noiseTex, float t) {
	vec2 noiseUV = worldXZ * (3.0 * TILING_SCALE) + vec2(t * 0.035, -t * 0.045);
	vec4 noise = texture(noiseTex, noiseUV);

	// Surge running up the beach, its phase broken up by noise so the lines
	// don't read as concentric rings.
	float surge = sin(shore * 9.0 - t * 1.6 + noise.r * 5.0) * 0.5 + 0.5;
	surge = smoothstep(0.40, 0.80, surge);

	// Lace of foam cells breaking up the outer edge of the surf, so the band
	// dissolves into the water instead of ending on a clean arc.
	float lace = smoothstep(0.48, 0.78, noise.g) * shore;

	// The band has to hug the beach. Widening it to cover the whole shore strip
	// swallows small lakes whole -- a one-cell lake is *all* shore strip, so it
	// comes out as a solid white blob. The pale ring this used to leave between
	// the water and the surf is handled by min_absorption in the water shaders,
	// not by drowning the gap in foam.
	float band = smoothstep(0.68, 0.93, shore);

	return clamp(max(band * 0.55, max(surge * band, lace * 0.45)), 0.0, 1.0);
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

// Light focused by the surface onto the sea floor. Two offset noise samples
// intersected give the characteristic web of bright lines.
float Caustics(vec2 worldXZ, float depthBelow, sampler2D noiseTex, float t) {
	if (depthBelow <= 0.02) {
		return 0.0;
	}
	vec2 uv1 = worldXZ * (3.6 * TILING_SCALE) + vec2(t * 0.035, t * 0.02);
	vec2 uv2 = worldXZ * (4.1 * TILING_SCALE) + vec2(-t * 0.028, t * 0.045);
	float web = min(texture(noiseTex, uv1).r, texture(noiseTex, uv2).g);
	web = smoothstep(0.34, 0.60, web);
	// Brightest just under the surface, fading as the floor drops away.
	return clamp(web * exp(-depthBelow * 0.8), 0.0, 1.0);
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
