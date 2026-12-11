// Shared uniforms and helpers for every hex-map shader. Included by the
// loader in front of each stage's source.

// Texture tiling must be an integer multiple of TILING_SCALE so that
// world-position-based sampling repeats exactly once per chunk. Otherwise
// teleporting a chunk column on a wrapping map would visibly shift its
// texturing, and the east and west map edges would not line up.
// Keep these in sync with HexMetrics.cs.
const float OUTER_TO_INNER = 0.866025404;
const float OUTER_RADIUS = 10.0;
const float CHUNK_SIZE_X = 5.0;
const float TILING_SCALE = 1.0 / (CHUNK_SIZE_X * 2.0 * OUTER_RADIUS / OUTER_TO_INNER);
const float PI = 3.14159265;

uniform mat4 u_view;
uniform mat4 u_proj;
uniform mat4 u_viewProj;
uniform mat4 u_invView;
uniform mat4 u_invProj;
uniform vec3 u_cameraPos;
uniform float u_time;

// Directional light (direction points towards the light), linear colours.
uniform vec3 u_lightDir;
uniform vec3 u_lightColor;
uniform vec3 u_ambient;
// Unexplored cells emit this so they read as empty space, not black terrain.
uniform vec3 u_background;

// Per-cell data texture: one pixel per cell, indexed by HexCell.Index.
// R visibility, G explored, B generator map data, A terrain type / 255.
// Point-filtered, repeating in U so features sampling by world position read
// the correct cell across a wrapping map's seam.
uniform sampler2D u_cellData;
uniform vec4 u_cellDataTexel; // (1/w, 1/h, w, h)
// While editing the map everything is shown: visibility and exploration on.
uniform int u_editMode;

vec4 hex_filter_cell_data(vec4 data) {
	if (u_editMode != 0) {
		data.x = 1.0;
		data.y = 1.0;
	}
	return data;
}

// Texel of a cell index in the per-cell textures.
vec2 hex_cell_uv(float idx) {
	vec2 uv;
	uv.x = (idx + 0.5) * u_cellDataTexel.x;
	float row = floor(uv.x);
	uv.x -= row;
	uv.y = (row + 0.5) * u_cellDataTexel.y;
	return uv;
}

// One cell's data from a cell index. .w comes back as the 0-255 terrain type.
vec4 hex_get_cell_data(float idx) {
	vec4 data = textureLod(u_cellData, hex_cell_uv(idx), 0.0);
	data.w *= 255.0;
	return hex_filter_cell_data(data);
}

// Resource view: the chosen resources' zones tinted over a muted map. Per
// cell (HexCellShaderData.ResourceData, same layout as u_cellData): rgb the
// sRGB colour of the resource the cell shows, alpha how strongly (0 none,
// else 0.3 up to 1 at the most there is).
uniform sampler2D u_resourceData;
uniform int u_resourceMode;

// One cell's view colour (linear) premultiplied by its strength, strength in .a.
// Dark kinds (coal) are lifted to a minimum brightness, or their zone would
// vanish into the darkened map.
vec4 hex_get_resource(float idx) {
	if (u_resourceMode == 0) {
		return vec4(0.0);
	}
	vec4 r = textureLod(u_resourceData, hex_cell_uv(idx), 0.0);
	vec3 c = pow(r.rgb, vec3(2.2));
	c *= max(1.0, 0.3 / max(dot(c, vec3(0.2126, 0.7152, 0.0722)), 1e-3));
	return vec4(c * r.a, r.a);
}

// Applied to a finished (lit) colour, with the cells' view values already
// blended by the cell weights. The map goes grey and dark so the zones read at
// a glance; the tint keeps some of the relief's light and shade.
vec3 ResourceView(vec3 color, vec4 resource) {
	if (u_resourceMode == 0) {
		return color;
	}
	float luma = dot(color, vec3(0.2126, 0.7152, 0.0722));
	vec3 muted = vec3(luma * 0.2);
	float s = resource.a;
	vec3 tint = resource.rgb / max(s, 1e-4) * (0.8 + 1.2 * luma);
	// Amount shows as both brightness and coverage. Squared: the filmic
	// tonemap flattens bright tints, so a linear ramp barely shows.
	return mix(muted, tint * (0.15 + 0.85 * s * s), min(1.0, s * 3.0));
}

// Cell data from XZ offset coordinates (features carry no cell indices).
vec4 hex_get_cell_data_coord(vec2 cell_data_coordinates) {
	vec2 uv = cell_data_coordinates + 0.5;
	uv.x *= u_cellDataTexel.x;
	uv.y *= u_cellDataTexel.y;
	return hex_filter_cell_data(textureLod(u_cellData, uv, 0.0));
}

// Physically based shading of one surface point under the sun plus a flat
// ambient term: Burley diffuse, GGX specular with Schlick Fresnel. The light
// colour already carries the factor of PI that cancels the 1/PI of the
// Lambert lobe, so a surface facing the sun shows albedo * light colour.
// `specular` is the 0..1 dielectric specular amount (F0 = 0.16 * s^2); `ao`
// darkens both direct and ambient light.
// Sun shadow and ambient occlusion, from two height maps baked from the meshes
// whenever the map changes (Render/ShadowBake). Heights are stored 0..1 over
// u_bakeY; outside the map they read as the lowest, so nothing is shadowed.
uniform sampler2D u_sunMap;  // highest surface on each ray towards the sun
uniform sampler2D u_topMap;  // highest surface straight up; its mips average wider areas
uniform vec4 u_bakeRect;     // x0, z0, 1/width, 1/height, world units
uniform vec2 u_bakeSlope;    // the sun's ground shift per unit of height (L.xz / L.y)
uniform vec2 u_bakeY;        // lowest height, 1/height range
uniform int u_bakeOn;        // 0: no shadows or occlusion (--off shadows)

// 1 in sunlight, 0 in shadow. Anything on this point's ray towards the sun that
// stands above it casts the shadow; the edge softens with the caster's height
// above the point, a penumbra. Pushed off the surface along its normal first,
// so a slope never shadows itself between texels.
float SunShadow(vec3 P, vec3 N) {
	if (u_bakeOn == 0) {
		return 1.0;
	}
	P += N * 0.35;
	vec2 uv = (P.xz - P.y * u_bakeSlope - u_bakeRect.xy) * u_bakeRect.zw;
	float caster = texture(u_sunMap, uv).r / u_bakeY.y + u_bakeY.x;
	return 1.0 - smoothstep(0.15, 1.2, caster - P.y);
}

// 1 open, lower where the surroundings stand above the point: valley floors,
// the feet of slopes and cliffs, the ground among trees and buildings.
float BakedOcclusion(vec3 P) {
	if (u_bakeOn == 0) {
		return 1.0;
	}
	vec2 uv = (P.xz - u_bakeRect.xy) * u_bakeRect.zw;
	float near = textureLod(u_topMap, uv, 2.0).r / u_bakeY.y + u_bakeY.x; // ~4 units round
	float wide = textureLod(u_topMap, uv, 4.0).r / u_bakeY.y + u_bakeY.x; // ~16 units
	float occlusion = 0.55 * clamp((near - P.y) / 2.5, 0.0, 1.0) + 0.45 * clamp((wide - P.y) / 7.0, 0.0, 1.0);
	return 1.0 - 0.65 * occlusion;
}

vec3 Shade(vec3 albedo, vec3 N, vec3 P, float specular, float roughness, float ao) {
	vec3 V = normalize(u_cameraPos - P);
	vec3 L = u_lightDir;
	vec3 H = normalize(L + V);
	float NdotL = max(dot(N, L), 0.0);
	float NdotV = max(dot(N, V), 1e-4);
	float NdotH = max(dot(N, H), 0.0);
	float LdotH = max(dot(L, H), 0.0);

	float fd90m1 = 2.0 * LdotH * LdotH * roughness - 0.5;
	float fdV = 1.0 + fd90m1 * pow(1.0 - NdotV, 5.0);
	float fdL = 1.0 + fd90m1 * pow(1.0 - NdotL, 5.0);
	vec3 diffuse = albedo * (NdotL * fdV * fdL);

	float a = max(roughness * roughness, 0.002);
	float a2 = a * a;
	float d = NdotH * NdotH * (a2 - 1.0) + 1.0;
	float D = a2 / (PI * d * d);
	float k = a * 0.5;
	float vis = 0.25 / ((NdotL * (1.0 - k) + k) * (NdotV * (1.0 - k) + k));
	float f0 = 0.16 * specular * specular;
	float F = f0 + (1.0 - f0) * pow(1.0 - LdotH, 5.0);
	float spec = D * vis * F * NdotL * PI;

	float sun = SunShadow(P, N);
	float open = BakedOcclusion(P);
	// Occlusion darkens the sky light fully and the sun a little (light bouncing
	// off the slopes around would have lit the hollow).
	return ((diffuse * mix(1.0, open, 0.35) + vec3(spec)) * u_lightColor * sun + albedo * u_ambient * open) * ao;
}
