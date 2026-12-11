// The surface's height, 0..1 over the map's height range (see bake.vs).
in float v_height;
out vec4 fragColor;

void main() {
	fragColor = vec4(v_height);
}
