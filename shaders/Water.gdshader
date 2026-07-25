shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Open water. Rather than being a translucent sheet, the surface is opaque and
// shows the sea floor through refraction: the scene behind is sampled with the
// ripple normal bending the ray, then tinted by how much water it travelled
// through. That avoids transparency sorting entirely and gives the wobble you
// get looking into real water.
//
// Depth is uniform now that the floor is a single shelf, so the deep colour
// dominates and the refracted floor only shows near the shore, where the water
// thins out.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 water_color : source_color = vec4(0.03, 0.16, 0.38, 1.0);
/// Colour the refracted floor is tinted towards before the water colour takes over.
uniform vec4 shallow_tint : source_color = vec4(0.35, 0.72, 0.78, 1.0);

/// Distance over which the water reaches its full colour and hides the floor.
uniform float absorption_distance = 5.0;
/// How far the ripples bend the view of the floor.
uniform float refraction_strength = 0.04;
uniform float wave_strength = 0.35;
uniform float fresnel_strength = 0.5;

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

float water_depth_at(vec2 screen_uv, float surface_view_z, mat4 inv_projection) {
	float raw = texture(depth_texture, screen_uv).r;
	vec3 ndc = vec3(screen_uv * 2.0 - 1.0, raw);
	vec4 view = inv_projection * vec4(ndc, 1.0);
	view.xyz /= view.w;
	return max(0.0, -view.z - surface_view_z);
}

void fragment() {
	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	float surface_view_z = -VERTEX.z;

	// Bend the view of the floor by the ripples, but only where there is actually
	// water behind the surface: sampling past the shoreline would smear land
	// across the water's edge.
	vec2 offset = n.xz * refraction_strength;
	vec2 refracted_uv = SCREEN_UV + offset;
	float refracted_depth = water_depth_at(refracted_uv, surface_view_z, INV_PROJECTION_MATRIX);
	if (refracted_depth <= 0.0) {
		refracted_uv = SCREEN_UV;
		refracted_depth = water_depth_at(SCREEN_UV, surface_view_z, INV_PROJECTION_MATRIX);
	}

	vec3 floor_color = texture(screen_texture, refracted_uv).rgb;

	// The further light travelled through water, the less floor survives.
	float absorbed = clamp(refracted_depth / absorption_distance, 0.0, 1.0);
	vec3 body = mix(floor_color * shallow_tint.rgb, water_color.rgb, absorbed);

	float fresnel = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 4.0);
	float crest = Waves(world_pos.xz, noise_tex, TIME);

	ALBEDO = clamp(body + fresnel * fresnel_strength * 0.4 + crest * 0.18, 0.0, 1.0) * visibility;
	// Opaque where known: the floor comes through refraction, not through alpha.
	ALPHA = explored;
	SPECULAR = 0.5 + fresnel * 0.5;
	ROUGHNESS = 0.04;
}
