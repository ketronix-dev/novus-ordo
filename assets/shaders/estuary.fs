// A river mouth's fan: shore water (uv.y = shore gradient) blended with river
// water (uv.x = riverness), carrying silt and flow streaks out into the sea.

const vec3 SILT = vec3(0.0732, 0.1706, 0.1473);    // sRGB (0.30, 0.45, 0.42)

void main() {
	WaterMaterial m = StandingWater(v_swamp);
	vec2 screen_uv = ScreenUV();
	float visibility = mix(0.25, 1.0, v_cell0.x * v_weights.r + v_cell1.x * v_weights.g);
	float explored = v_cell0.y * v_weights.r + v_cell1.y * v_weights.g;

	float shore = v_uv.y;
	float riverness = v_uv.x;
	float surface_z = v_viewDepth;
	float depth_below = max(0.0, SceneDepthAt(u_sceneDepth, screen_uv, u_invProj) - surface_z);

	float calm = 1.0 - shore * 0.75;
	vec3 n = OceanSurfaceNormal(v_worldPos.xz, u_noise, u_time, m.waveStrength * calm);
	vec3 world_view = normalize(u_cameraPos - v_worldPos);

	float ref_fade = smoothstep(0.0, 0.5, depth_below) * (1.0 - shore);
	vec2 refract_uv = screen_uv + n.xz * m.refraction * ref_fade;
	float refract_depth = SceneDepthAt(u_sceneDepth, refract_uv, u_invProj) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = screen_uv;
		refract_depth = depth_below;
	}

	float thickness = WaterThickness(u_sceneDepth, refract_uv, u_invProj, u_invView, v_worldPos.y);
	float absorbed = 1.0 - exp(-(thickness + m.shelf * Offshore()) / max(0.01, m.depthFade));
	absorbed = mix(m.minAbsorption, 1.0, absorbed);

	vec3 seabed = textureLod(u_sceneColor, refract_uv, 0.0).rgb;
	seabed += Caustics(v_worldPos.xz, refract_depth, u_noise, u_time) * m.causticStrength;

	// Silt muddies the river side of the fan, more so in its deeper water.
	vec3 silted_shallow = mix(m.shallow, SILT, riverness * 0.35);
	vec3 silted_deep = mix(m.deep, SILT, riverness * 0.65);
	vec3 body = SeaBody(seabed, silted_shallow, silted_deep, absorbed);
	body += SeaScatter(m.shallow, n, world_view, absorbed);

	float fresnel = SeaFresnel(n, world_view);
	vec3 surface = mix(body, SeaReflection(n, world_view), fresnel);

	float flow = clamp(River(v_uv2, u_noise, u_time), 0.0, 1.0);
	surface = mix(surface, surface * 1.15, flow * riverness * 0.5);

	float surf = Foam(shore, v_worldPos.xz, u_noise, u_time);
	float contact = DepthIntersectionFoam(depth_below, v_worldPos.xz, u_noise, u_time, m.foamDistance)
		* (1.0 - smoothstep(0.30, 0.75, shore));
	float churn = flow * riverness * 0.2;
	float foam = clamp(max(max(surf, contact), churn), 0.0, 1.0);
	surface = mix(surface, FoamLit(m.foam, n), foam);

	fragColor = WaterOutput(
		max(surface, 0.0) * visibility, n,
		mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored,
		mix(mix(0.03, 0.12, absorbed), 0.65, foam),
		explored * max(smoothstep(0.02, 0.40, thickness), foam));
}
