// Open sea: transparent water over the seabed.
//   - Crystal transparent shallow water over sand (min absorption 0.10, depth fade 4.5)
//   - Oceanic palette: coastal turquoise to deep navy
//   - Ocean swells & glittering ripples (wave strength 0.55)
//   - Crisp, aerated white seafoam

const vec3 SHALLOW = vec3(0.0134, 0.2330, 0.3185); // sRGB (0.12, 0.52, 0.60)
// Deep water is still dark, but not near-black: with the map's water only
// ever one elevation step deep, near-black turned every pond into an ink blot.
const vec3 DEEP = vec3(0.0039, 0.0397, 0.1473);    // sRGB (0.05, 0.22, 0.42)
const vec3 FOAM = vec3(0.9114, 0.9551, 1.0);       // sRGB (0.96, 0.98, 1.0)
// Stands in for the sky the surface reflects.
const vec3 SKY = vec3(0.2140, 0.3931, 0.5705);     // sRGB (0.50, 0.66, 0.78)

// Water thickness over which the deep colour is reached. A generated map's
// water is exactly one step -- 1.5 world units -- deep everywhere; 4.5 lands
// that near a third, so the seabed reads through and hand-painted deeper water
// still sinks to the deep colour.
const float DEPTH_FADE = 4.5;
const float WAVE_STRENGTH = 0.55;
const float REFRACTION_STRENGTH = 0.018;
// How thin the water has to get before geometry breaking the surface grows a
// contact ring. Must stay equal across sea, shore and estuary -- they meet
// along shared edges.
const float FOAM_DISTANCE = 0.26;
const float CAUSTIC_STRENGTH = 0.5;
// Floor on absorption (0.10 = transparent shallow water revealing seabed).
const float MIN_ABSORPTION = 0.10;

void main() {
	vec2 screen_uv = ScreenUV();
	float visibility = mix(0.25, 1.0, dot(vec3(v_cell0.x, v_cell1.x, v_cell2.x), v_weights));
	float explored = dot(vec3(v_cell0.y, v_cell1.y, v_cell2.y), v_weights);

	float surface_z = v_viewDepth;
	float depth_below = max(0.0, SceneDepthAt(u_sceneDepth, screen_uv, u_invProj) - surface_z);

	vec3 n = OceanSurfaceNormal(v_worldPos.xz, u_noise, u_time, WAVE_STRENGTH);
	vec3 world_view = normalize(u_cameraPos - v_worldPos);

	// Refract the floor, easing the offset off as the water thins so the
	// distortion can't drag the beach out over the waterline.
	float ref_fade = smoothstep(0.0, 0.6, depth_below);
	vec2 refract_uv = screen_uv + n.xz * REFRACTION_STRENGTH * ref_fade;
	float refract_depth = SceneDepthAt(u_sceneDepth, refract_uv, u_invProj) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = screen_uv;      // offset landed on dry ground
		refract_depth = depth_below;
	}

	// Beer-Lambert: how much of the floor survives the trip up, measured down
	// the water column rather than along the view ray.
	float thickness = WaterThickness(u_sceneDepth, refract_uv, u_invProj, u_invView, v_worldPos.y);
	float absorbed = 1.0 - exp(-thickness / max(0.01, DEPTH_FADE));
	absorbed = mix(MIN_ABSORPTION, 1.0, absorbed);

	// Dynamic depth blur: shallow floor is sharp, deep floor diffuses naturally.
	float blur_lod = mix(0.1, 1.8, absorbed);
	vec3 seabed = textureLod(u_sceneColor, refract_uv, blur_lod).rgb;

	// Sunlight focused on the floor, so it belongs on the seabed term.
	seabed += Caustics(v_worldPos.xz, refract_depth, u_noise, u_time) * CAUSTIC_STRENGTH;

	vec3 body = SeaBody(seabed, SHALLOW, DEEP, absorbed);
	body += SeaScatter(SHALLOW, n, world_view, absorbed);

	float fresnel = SeaFresnel(n, world_view);
	vec3 surface = mix(body, SeaSky(SKY, n, world_view), fresnel * 0.65);

	// Foam only where geometry breaks the surface, plus a hint on the crests.
	float crest = Waves(v_worldPos.xz, u_noise, u_time, surface_z);
	float foam = clamp(
		DepthIntersectionFoam(depth_below, v_worldPos.xz, u_noise, u_time, FOAM_DISTANCE)
		+ crest * 0.12,
		0.0, 1.0);
	surface = mix(surface, FOAM, foam);

	// Opaque where explored: the floor arrives through the screen sample above,
	// so alpha is free to carry the fog of war alone.
	fragColor = WaterOutput(
		clamp(surface, 0.0, 1.0) * visibility, n,
		mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored,
		mix(mix(0.03, 0.12, absorbed), 0.65, foam),
		explored);
}
