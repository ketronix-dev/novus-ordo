// Roads are decals blended over the terrain. U goes 1 at the road's middle to
// 0 at its edge; smoothstep gives a solid core with a quick fade, and noise
// makes the edges rugged and the colour a bit dirty.
in vec3 v_worldPos;
in vec3 v_normal;
in vec3 v_weights;
in vec2 v_uv;
in vec4 v_cell0;
in vec4 v_cell1;

uniform sampler2D u_noise;
const vec3 ROAD = vec3(0.1473, 0.0732, 0.0397); // sRGB (0.42, 0.3, 0.22)

out vec4 fragColor;

void main() {
	float visibility = mix(0.25, 1.0, v_cell0.x * v_weights.r + v_cell1.x * v_weights.g);
	float explored = v_cell0.y * v_weights.r + v_cell1.y * v_weights.g;

	vec4 noise = texture(u_noise, v_worldPos.xz * (3.0 * TILING_SCALE));
	float blend = v_uv.x;
	blend *= noise.x + 0.5;
	blend = smoothstep(0.4, 0.7, blend);

	vec3 c = ROAD * (noise.y * 0.75 + 0.25) * visibility;
	vec3 color = Shade(c, normalize(v_normal), v_worldPos, 0.5 * explored, 0.9, 1.0);
	fragColor = vec4(color, blend * explored);
}
