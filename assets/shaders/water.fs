// Open sea: transparent water over the seabed.
//   - Crystal transparent shallow water over sand (min absorption 0.10, depth fade 3.0)
//   - Oceanic palette: coastal turquoise to deep navy
//   - Ocean swells & glittering ripples (wave strength 0.45)
//   - Crisp, aerated white seafoam

void main() {
	WaterMaterial m = StandingWater(v_swamp);
	vec2 screen_uv = ScreenUV();
	float visibility = mix(0.25, 1.0, dot(vec3(v_cell0.x, v_cell1.x, v_cell2.x), v_weights));
	float explored = dot(vec3(v_cell0.y, v_cell1.y, v_cell2.y), v_weights);

	float surface_z = v_viewDepth;
	float depth_below = max(0.0, SceneDepthAt(u_sceneDepth, screen_uv, u_invProj) - surface_z);

	vec3 n = OceanSurfaceNormal(v_worldPos.xz, u_noise, u_time, m.waveStrength);
	vec3 world_view = normalize(u_cameraPos - v_worldPos);

	// Refract the floor, easing the offset off as the water thins so the
	// distortion can't drag the beach out over the waterline.
	float ref_fade = smoothstep(0.0, 0.5, depth_below);
	vec2 refract_uv = screen_uv + n.xz * m.refraction * ref_fade;
	float refract_depth = SceneDepthAt(u_sceneDepth, refract_uv, u_invProj) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = screen_uv;      // offset landed on dry ground
		refract_depth = depth_below;
	}

	// Beer-Lambert: how much of the floor survives the trip up, measured down
	// the water column rather than along the view ray.
	float thickness = WaterThickness(u_sceneDepth, refract_uv, u_invProj, u_invView, v_worldPos.y);
	float absorbed = 1.0 - exp(-(thickness + m.shelf * Offshore()) / max(0.01, m.depthFade));
	absorbed = mix(m.minAbsorption, 1.0, absorbed);

	vec3 seabed = textureLod(u_sceneColor, refract_uv, 0.0).rgb;

	// Sunlight focused on the floor, so it belongs on the seabed term.
	seabed += Caustics(v_worldPos.xz, refract_depth, u_noise, u_time) * m.causticStrength;

	vec3 body = SeaBody(seabed, m.shallow, m.deep, absorbed);
	body += SeaScatter(m.shallow, n, world_view, absorbed);

	float fresnel = SeaFresnel(n, world_view);
	vec3 surface = mix(body, SeaReflection(n, world_view), fresnel);

	// Foam only where geometry breaks the surface. Whitecaps on a sea this
	// small read as dust scattered over the water, not as waves.
	float foam = DepthIntersectionFoam(depth_below, v_worldPos.xz, u_noise, u_time, m.foamDistance);
	surface = mix(surface, FoamLit(m.foam, n), foam);

	// Opaque where explored: the floor arrives through the screen sample above,
	// so alpha is free to carry the fog of war alone.
	fragColor = WaterOutput(
		max(surface, 0.0) * visibility, n,
		mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored,
		mix(mix(0.03, 0.12, absorbed), 0.65, foam),
		explored);
}
