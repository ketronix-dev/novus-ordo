shader_type spatial;
render_mode blend_mix, cull_disabled, diffuse_burley, specular_schlick_ggx;

// River mouth: the patch where a river fans out into coastal water.
//
// The water body here is deliberately identical to WaterShore's -- same palette,
// same absorption, same fresnel. The estuary shares a mesh edge with the shore
// water, and any difference in how the two shade the water itself shows up as a
// band along that seam. What the estuary adds on top is the river: flow streaks
// pushing out from the mouth, and foam where the current meets the surf.
//
// Mesh UVs: UV.y is the shore gradient (1 at the beach, 0 seaward), UV.x blends
// coastal water into river water, and UV2 carries the river's flow coordinates.

#include "res://shaders/Water.gdshaderinc"
#include "res://shaders/WaterSurface.gdshaderinc"
#include "res://shaders/HexCellData.gdshaderinc"

uniform sampler2D noise_tex : filter_linear_mipmap, repeat_enable;
uniform sampler2D depth_texture : hint_depth_texture, filter_linear_mipmap;
uniform sampler2D screen_texture : hint_screen_texture, filter_linear_mipmap;

// Kept identical to WaterShore; see the note above. These had drifted to a
// brighter, far more transparent palette of their own (0.16/0.72/0.72 over a
// depth_fade of 1.8 and a min_absorption of 0.03), which is what drew a river
// mouth as a pale patch laid over the sea rather than as part of it.
uniform vec4 shallow_color : source_color = vec4(0.12, 0.52, 0.60, 1.0);
uniform vec4 deep_color : source_color = vec4(0.05, 0.22, 0.42, 1.0);
uniform vec4 foam_color : source_color = vec4(0.96, 0.98, 1.0, 1.0);
uniform vec4 sky_color : source_color = vec4(0.50, 0.66, 0.78, 1.0);
/// Silt the river carries out into the bay, mixed in towards the mouth.
uniform vec4 silt_color : source_color = vec4(0.30, 0.45, 0.42, 1.0);

uniform float depth_fade = 4.5;
uniform float wave_strength = 0.45;
uniform float refraction_strength = 0.014;
uniform float foam_distance = 0.26;
uniform float caustic_strength = 0.6;
uniform float min_absorption : hint_range(0.0, 1.0) = 0.10;

varying vec3 world_pos;
varying float visibility;
varying float explored;

void vertex() {
	world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;

	vec3 indices = CUSTOM0.xyz;
	vec4 cell0 = hex_get_cell_data(indices, 0);
	vec4 cell1 = hex_get_cell_data(indices, 1);
	visibility = cell0.x * COLOR.r + cell1.x * COLOR.g;
	visibility = mix(0.25, 1.0, visibility);
	explored = cell0.y * COLOR.r + cell1.y * COLOR.g;
}

void fragment() {
	float shore = UV.y;
	float riverness = UV.x;

	float surface_z = -VERTEX.z;
	float depth_below = max(
		0.0, SceneDepthAt(depth_texture, SCREEN_UV, INV_PROJECTION_MATRIX) - surface_z);

	// Ripples calm down as the water runs up the sand, matching WaterShore.
	float calm = 1.0 - shore * 0.75;
	vec3 n = OceanSurfaceNormal(world_pos.xz, noise_tex, TIME, wave_strength * calm);
	NORMAL = normalize((VIEW_MATRIX * vec4(n, 0.0)).xyz);

	float ref_fade = smoothstep(0.0, 0.5, depth_below) * (1.0 - shore);
	vec2 refract_uv = SCREEN_UV + n.xz * refraction_strength * ref_fade;
	float refract_depth =
		SceneDepthAt(depth_texture, refract_uv, INV_PROJECTION_MATRIX) - surface_z;
	if (refract_depth <= 0.0) {
		refract_uv = SCREEN_UV;
		refract_depth = depth_below;
	}

	// How much water the light actually travels through, measured straight down
	// rather than along the view ray -- see WaterThickness.
	float thickness = WaterThickness(
		depth_texture, refract_uv, INV_PROJECTION_MATRIX, INV_VIEW_MATRIX, world_pos.y);

	// Plain depth; see the note in WaterShore on why the shore term was dropped.
	float absorbed = 1.0 - exp(-thickness / max(0.01, depth_fade));
	absorbed = mix(min_absorption, 1.0, absorbed);

	float blur_lod = mix(0.1, 1.8, absorbed);
	vec3 seabed = textureLod(screen_texture, refract_uv, blur_lod).rgb;
	seabed += Caustics(world_pos.xz, refract_depth, noise_tex, TIME) * caustic_strength;

	// Towards the mouth the water carries the river's silt, which is what makes
	// a real estuary read as a distinct plume rather than as plain sea. The silt
	// tints the shallow and deep terms fed into the shared body formula rather
	// than replacing the formula: with riverness 0 this is SeaBody on the shore's
	// own palette, bit for bit, so the fan's outer edges dissolve against the
	// water around them instead of ending on a visible polygon.
	vec3 silted_shallow = mix(shallow_color.rgb, silt_color.rgb, riverness * 0.35);
	vec3 silted_deep = mix(deep_color.rgb, silt_color.rgb, riverness * 0.65);
	vec3 body = SeaBody(seabed, silted_shallow, silted_deep, absorbed);

	// Silt-free scatter: the translucency term belongs to the water, and feeding
	// it the silted colour would tint the estuary's crests differently from the
	// shore's right where the two meshes meet.
	body += SeaScatter(shallow_color.rgb, NORMAL, VIEW, absorbed);

	float fresnel = SeaFresnel(NORMAL, VIEW);
	vec3 world_view = normalize(INV_VIEW_MATRIX[3].xyz - world_pos);
	vec3 surface = mix(body, SeaSky(sky_color.rgb, n, world_view), fresnel * 0.65);

	// Outflow streaks, brightest at the mouth and dying out into the bay.
	float flow = clamp(River(UV2, noise_tex, TIME), 0.0, 1.0);
	surface = mix(surface, surface * 1.15, flow * riverness * 0.5);

	// Surf along the beach, contact foam on anything breaking the surface, and
	// the churn where the outflow shoulders into the incoming waves.
	// Contact foam held off the beach exactly as WaterShore does it; see the note
	// there. The two share a mesh edge, so this has to match.
	float surf = Foam(shore, world_pos.xz, noise_tex, TIME);
	float contact = DepthIntersectionFoam(
		depth_below, world_pos.xz, noise_tex, TIME, foam_distance)
		* (1.0 - smoothstep(0.30, 0.75, shore));
	float churn = flow * riverness * 0.7;
	float foam = clamp(max(max(surf, contact), churn), 0.0, 1.0);
	surface = mix(surface, foam_color.rgb, foam);

	ALBEDO = clamp(surface, 0.0, 1.0) * visibility;
	// Same waterline feather as WaterShore, and for the same reason it has to be
	// the same: the fan shares a mesh edge with the shore strip, so a fan that
	// stayed opaque where the strip faded would put a step back into exactly the
	// join this shader exists to hide. Driven by thickness, not by `shore`, so it
	// follows the ground rather than the cell outline.
	ALPHA = explored * smoothstep(0.02, 0.40, thickness);
	// Matched to WaterShore: a duller or rougher patch of water butted against a
	// sharper one shows the seam under the sun's glitter even when the albedo
	// already agrees.
	SPECULAR = mix(mix(0.4, 1.0, fresnel), 0.1, foam) * explored;
	ROUGHNESS = mix(mix(0.03, 0.12, absorbed), 0.65, foam);
}
