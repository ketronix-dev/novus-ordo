// The beach strip between open sea and land. Same water as water.fs, plus a
// surf band driven by the shore gradient in uv.y (1 at the beach, 0 at sea).

const vec3 SHALLOW = vec3(0.0134, 0.2330, 0.3185); // sRGB (0.12, 0.52, 0.60)
const vec3 DEEP = vec3(0.0039, 0.0397, 0.1473);    // sRGB (0.05, 0.22, 0.42)
const vec3 FOAM = vec3(0.9114, 0.9551, 1.0);       // sRGB (0.96, 0.98, 1.0)
const vec3 SKY = vec3(0.2140, 0.3931, 0.5705);     // sRGB (0.50, 0.66, 0.78)
const float DEPTH_FADE = 4.5;
const float WAVE_STRENGTH = 0.45;
const float REFRACTION_STRENGTH = 0.014;
const float FOAM_DISTANCE = 0.26;
const float CAUSTIC_STRENGTH = 0.6;
const float MIN_ABSORPTION = 0.10;

void main() {
	vec2 screen_uv = ScreenUV();
	float visibility = mix(0.25, 1.0, dot(vec3(v_cell0.x, v_cell1.x, v_cell2.x), v_weights));
	float explored = dot(vec3(v_cell0.y, v_cell1.y, v_cell2.y), v_weights);

	float shore = v_uv.y;
	float surface_z = v_viewDepth;
	float depth_below = max(0.0, SceneDepthAt(u_sceneDepth, screen_uv, u_invProj) - surface_z);

	// Calmer towards the beach.
	vec3 n = OceanSurfaceNormal(v_worldPos.xz, u_noise, u_time, WAVE_STRENGTH * (1.0 - shore * 0.75));
	vec3 world_view = normalize(u_cameraPos - v_worldPos);

	float ref_fade = smoothstep(0.0, 0.5, depth_below) * (1.0 - shore);
	vec2 refract_uv = screen_uv + n.xz * REFRACTION_STRENGTH * ref_fade;
	float refract_depth = SceneDepthAt(u_sceneDepth, refract_uv, u_invProj) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = screen_uv;
		refract_depth = depth_below;
	}

	float thickness = WaterThickness(u_sceneDepth, refract_uv, u_invProj, u_invView, v_worldPos.y);
	float absorbed = 1.0 - exp(-thickness / max(0.01, DEPTH_FADE));
	absorbed = mix(MIN_ABSORPTION, 1.0, absorbed);

	float blur_lod = mix(0.1, 1.8, absorbed);
	vec3 seabed = textureLod(u_sceneColor, refract_uv, blur_lod).rgb;
	seabed += Caustics(v_worldPos.xz, refract_depth, u_noise, u_time) * CAUSTIC_STRENGTH;

	vec3 body = SeaBody(seabed, SHALLOW, DEEP, absorbed);
	body += SeaScatter(SHALLOW, n, world_view, absorbed);

	float fresnel = SeaFresnel(n, world_view);
	vec3 surface = mix(body, SeaSky(SKY, n, world_view), fresnel * 0.65);

	float surf = Foam(shore, v_worldPos.xz, u_noise, u_time);
	// Contact foam fades out across the surf so the two don't double up.
	float contact = DepthIntersectionFoam(depth_below, v_worldPos.xz, u_noise, u_time, FOAM_DISTANCE)
		* (1.0 - smoothstep(0.30, 0.75, shore));
	float foam = clamp(max(surf, contact), 0.0, 1.0);
	surface = mix(surface, FOAM, foam);

	// The water fades out over the last fraction of a unit so the waterline
	// meets the sand softly instead of on a hard polygon edge.
	float waterline = smoothstep(0.02, 0.40, thickness);
	fragColor = WaterOutput(
		clamp(surface, 0.0, 1.0) * visibility, n,
		mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored,
		mix(mix(0.03, 0.12, absorbed), 0.65, foam),
		explored * waterline);
}
