shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// Open water.
//
// The sea here is about 1.5 world units thick, so every depth constant is sized
// to that. The seabed reaches the eye through the screen texture rather than
// through alpha blending: sampling it directly and keeping the surface opaque
// means the refraction offset and the absorption are the only things deciding
// what shows, instead of them fighting the blend for the same pixels.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

uniform vec4 shallow_color : source_color = vec4(0.30, 0.66, 0.66, 1.0);
uniform vec4 deep_color : source_color = vec4(0.05, 0.24, 0.36, 1.0);
uniform vec4 foam_color : source_color = vec4(0.95, 0.98, 1.0, 1.0);
/// Stands in for the sky the surface reflects.
uniform vec4 sky_color : source_color = vec4(0.55, 0.68, 0.78, 1.0);

/// Water thickness over which the deep colour is reached.
uniform float depth_fade = 1.1;
/// Surface ripple strength.
uniform float wave_strength = 0.45;
uniform float refraction_strength = 0.02;
/// Foam band width. Must stay well under the water thickness, or foam covers
/// the whole sea instead of tracing the coast.
uniform float foam_distance = 0.45;
uniform float caustic_strength = 0.5;
/// Floor on absorption. Without it, water thin enough shows the seabed almost
/// unaltered, which puts a bright ring between the open water and the surf.
uniform float min_absorption : hint_range(0.0, 1.0) = 0.38;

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

float scene_depth_at(vec2 uv, mat4 inv_projection) {
	float raw = texture(depth_texture, uv).r;
	vec4 view = inv_projection * vec4(vec3(uv * 2.0 - 1.0, raw), 1.0);
	return -(view.z / view.w);
}

void fragment() {
	float surface_z = -VERTEX.z;
	float depth_below = max(0.0, scene_depth_at(SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	vec3 n = WaveNormal(world_pos.xz, noise_tex, TIME, wave_strength);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	// Refract the floor, easing the offset off as the water thins so the
	// distortion can't drag the beach out over the waterline.
	float ref_fade = smoothstep(0.0, 0.6, depth_below);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth = scene_depth_at(refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;      // offset landed on dry ground
		refract_depth = depth_below;
	}

	// Beer-Lambert: how much of the floor survives the trip up.
	float absorbed = 1.0 - exp(-refract_depth / max(0.01, depth_fade));
	absorbed = mix(min_absorption, 1.0, absorbed);

	// Dynamic depth blur: shallow floor is sharp, deep floor diffuses naturally.
	float blur_lod = mix(0.2, 2.2, absorbed);
	vec3 seabed = textureLod(screen_texture, refract_uv, blur_lod).rgb;

	// Sunlight focused on the floor, so it belongs on the seabed term.
	seabed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	vec3 tint = mix(shallow_color.rgb, deep_color.rgb, absorbed);
	vec3 body = mix(seabed * tint, tint, absorbed);

	// Subsurface scattering: optical translucency when looking into wave slopes.
	vec3 light_dir = vec3(0.3, 0.8, 0.4);
	float sss_factor = max(0.0, dot(VIEW, -(NORMAL + light_dir * 0.4)));
	float sss = pow(sss_factor, 3.0) * (1.0 - absorbed * 0.6);
	body += shallow_color.rgb * 0.22 * sss;

	// Schlick: near-transparent looking down, near-mirror at grazing angles.
	float fresnel = 0.02 + 0.98 * pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 5.0);
	vec3 surface = mix(body, sky_color.rgb, fresnel * 0.65);

	// Foam only where geometry breaks the surface, plus a hint on the crests.
	float crest = Waves(world_pos.xz, noise_tex, TIME);
	float foam = clamp(
		DepthIntersectionFoam(depth_below, world_pos.xz, noise_tex, TIME, foam_distance)
		+ crest * 0.10,
		0.0, 1.0);
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	// Opaque where explored: the floor arrives through the screen sample above,
	// so alpha is free to carry the fog of war alone.
	ALPHA = explored;
	SPECULAR = mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored;
	ROUGHNESS = mix(mix(0.03, 0.12, absorbed), 0.65, foam);
}
