shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Open water, built on the model in GPU Gems 1, ch.1 (Finch, Cyan Worlds) with
// physically-motivated shading on top:
//
//   waves       sum of sharpened directional sines with analytic normals, wave
//               speed from the deep-water dispersion relation, so swells and
//               chop move at different rates (see Water.gdshaderinc)
//   absorption  Beer-Lambert extinction per colour channel, so red dies first
//               and the water goes blue-green with distance rather than being
//               tinted by a flat lerp
//   fresnel     Schlick's approximation drives how much of the surface is sky
//               reflection versus how much is the sea floor showing through
//   refraction  the floor is sampled through the surface, offset by the wave
//               normal, so it wobbles the way it does through real water
//   shore       waves flatten as the water thins, and foam gathers where the
//               water is shallow and on wave crests
//
// The mesh is one quad per cell, so there is no useful geometric displacement to
// do; everything lives in the normal. That matches the chapter's own finding
// that the fine normal-scale waves dominate the realism regardless.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

/// Extinction per metre for red, green, blue. Red is absorbed fastest, which is
/// why deep water reads blue.
uniform vec3 absorption = vec3(0.46, 0.09, 0.06);
/// Colour of light scattered back out of the body of water.
uniform vec4 scatter_color : source_color = vec4(0.06, 0.36, 0.42, 1.0);
/// What the surface reflects. Our sky is a flat backdrop, so this stands in for it.
uniform vec4 sky_color : source_color = vec4(0.42, 0.55, 0.68, 1.0);

uniform float wave_strength : hint_range(0.0, 3.0) = 0.75;
/// Wavelength of the largest wave. Kept well under a cell, or the crests read as
/// stripes across the map rather than as water.
uniform float wave_scale = 11.0;
/// The sea is only a step deep geometrically; this stretches the optical path so
/// it still absorbs like open water instead of a puddle.
uniform float optical_depth_scale = 7.0;
uniform float refraction_strength = 0.05;
/// Depth over which waves flatten out and foam builds as the water shallows.
uniform float shore_distance = 3.0;
uniform float foam_amount : hint_range(0.0, 1.0) = 0.55;

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	vec4 cell2 = hex_get_cell_data(indices, 2);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g + cell2.x * COLOR.b;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g + cell2.y * COLOR.b;
}

// Thickness of water between this surface and whatever is behind it.
float water_thickness(vec2 screen_uv, float surface_view_z, mat4 inv_projection) {
	float raw = texture(depth_texture, screen_uv).r;
	vec3 ndc = vec3(screen_uv * 2.0 - 1.0, raw);
	vec4 view = inv_projection * vec4(ndc, 1.0);
	view.xyz /= view.w;
	return max(0.0, -view.z - surface_view_z);
}

void fragment() {
	float surface_view_z = -VERTEX.z;
	float thickness = water_thickness(SCREEN_UV, surface_view_z, INV_PROJECTION_MATRIX);

	// Waves lie down as the water shallows, so they don't chop through the beach.
	float shore = clamp(thickness / shore_distance, 0.0, 1.0);

	vec3 n_world = WaveNormal(world_pos.xz, TIME, wave_strength * shore, wave_scale);
	NORMAL = normalize((VIEW_MATRIX * vec4(n_world, 0.0)).xyz);

	// Refract the floor by the surface slope. Where the offset would sample past
	// the shoreline there is no water behind it, so fall back to the straight
	// sample rather than smearing land across the water's edge.
	vec2 refracted_uv = SCREEN_UV + n_world.xz * refraction_strength * shore;
	float refracted_thickness =
		water_thickness(refracted_uv, surface_view_z, INV_PROJECTION_MATRIX);
	if (refracted_thickness <= 0.0) {
		refracted_uv = SCREEN_UV;
		refracted_thickness = thickness;
	}
	vec3 floor_color = texture(screen_texture, refracted_uv).rgb;

	// Beer-Lambert: what survives the round trip down to the floor and back.
	float optical_depth = refracted_thickness * optical_depth_scale;
	vec3 transmitted = floor_color * exp(-absorption * optical_depth);
	// What the body of water scatters back on its own.
	vec3 scattered = scatter_color.rgb * (1.0 - exp(-absorption * optical_depth));
	vec3 body = transmitted + scattered;

	// Schlick: water reflects ~2% head-on and approaches a mirror at grazing angles.
	float cos_theta = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	float fresnel = 0.02 + 0.98 * pow(1.0 - cos_theta, 5.0);

	vec3 surface = mix(body, sky_color.rgb, fresnel);

	// Foam where the water is thin, plus a little on the crests offshore.
	// Foam belongs at the waterline. Offshore it is only a faint sparkle on the
	// sharpest crests, or it reads as clouds floating on the sea.
	float crest = smoothstep(0.80, 1.00, WaveCrest(world_pos.xz, TIME, wave_scale) * 0.5);
	float foam = max(pow(1.0 - shore, 1.5), crest * shore * 0.12) * foam_amount;
	surface = mix(surface, vec3(1.0), foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	ALPHA = explored;
	// Calm water is almost a mirror; foam and shallows scatter.
	SPECULAR = mix(0.4, 1.0, fresnel);
	ROUGHNESS = mix(0.35, 0.02, shore) + foam * 0.4;
}
