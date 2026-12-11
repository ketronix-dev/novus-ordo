// FXAA (after Timothy Lottes' FXAA 3.11 quality preset, as laid out in Simon
// Rodriguez's "Implementing FXAA"): finds edges by local luma contrast, walks
// along each to its ends, and blends across it by how far this pixel sits from
// the nearer end. Reads the tonemapped sRGB image, so luma is perceptual.
in vec2 v_uv;
uniform sampler2D u_ldr;
uniform vec2 u_texel; // 1 / target size
out vec4 fragColor;

const float EDGE_MIN = 0.0312;   // ignore contrast below this (dark noise)
const float EDGE_MAX = 0.125;    // ...or below this share of the local maximum
const float SUBPIXEL = 0.75;     // how much single-pixel detail is smoothed
const int STEPS = 12;
const float QUALITY[12] = float[](1.0, 1.0, 1.0, 1.0, 1.0, 1.5, 2.0, 2.0, 2.0, 2.0, 4.0, 8.0);

float Luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }
float LumaAt(vec2 uv) { return Luma(textureLod(u_ldr, uv, 0.0).rgb); }

void main() {
	vec3 centre = textureLod(u_ldr, v_uv, 0.0).rgb;
	float lC = Luma(centre);
	float lD = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(0, -1)).rgb);
	float lU = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(0, 1)).rgb);
	float lL = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(-1, 0)).rgb);
	float lR = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(1, 0)).rgb);
	float lMin = min(lC, min(min(lD, lU), min(lL, lR)));
	float lMax = max(lC, max(max(lD, lU), max(lL, lR)));
	float range = lMax - lMin;
	if (range < max(EDGE_MIN, lMax * EDGE_MAX)) {
		fragColor = vec4(centre, 1.0);
		return;
	}

	float lDL = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(-1, -1)).rgb);
	float lUR = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(1, 1)).rgb);
	float lUL = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(-1, 1)).rgb);
	float lDR = Luma(textureLodOffset(u_ldr, v_uv, 0.0, ivec2(1, -1)).rgb);
	float lDU = lD + lU, lLR = lL + lR;
	float lLeft = lDL + lUL, lDown = lDL + lDR, lRight = lDR + lUR, lUp = lUR + lUL;
	float edgeH = abs(-2.0 * lL + lLeft) + abs(-2.0 * lC + lDU) * 2.0 + abs(-2.0 * lR + lRight);
	float edgeV = abs(-2.0 * lU + lUp) + abs(-2.0 * lC + lLR) * 2.0 + abs(-2.0 * lD + lDown);
	bool horizontal = edgeH >= edgeV;

	// Which side of the edge this pixel is on, and a step across it.
	float l1 = horizontal ? lD : lL, l2 = horizontal ? lU : lR;
	float g1 = l1 - lC, g2 = l2 - lC;
	bool steep1 = abs(g1) >= abs(g2);
	float gradient = 0.25 * max(abs(g1), abs(g2));
	float stepLen = horizontal ? u_texel.y : u_texel.x;
	float lAvg;
	if (steep1) {
		stepLen = -stepLen;
		lAvg = 0.5 * (l1 + lC);
	} else {
		lAvg = 0.5 * (l2 + lC);
	}
	vec2 uv = v_uv;
	if (horizontal) uv.y += stepLen * 0.5; else uv.x += stepLen * 0.5;

	// Walk both ways along the edge until the luma leaves the edge's average.
	vec2 along = horizontal ? vec2(u_texel.x, 0.0) : vec2(0.0, u_texel.y);
	vec2 uv1 = uv - along, uv2 = uv + along;
	float end1 = LumaAt(uv1) - lAvg, end2 = LumaAt(uv2) - lAvg;
	bool done1 = abs(end1) >= gradient, done2 = abs(end2) >= gradient;
	if (!done1) uv1 -= along;
	if (!done2) uv2 += along;
	for (int i = 2; i < STEPS && !(done1 && done2); i++) {
		if (!done1) end1 = LumaAt(uv1) - lAvg;
		if (!done2) end2 = LumaAt(uv2) - lAvg;
		done1 = abs(end1) >= gradient;
		done2 = abs(end2) >= gradient;
		if (!done1) uv1 -= along * QUALITY[i];
		if (!done2) uv2 += along * QUALITY[i];
	}

	float d1 = horizontal ? v_uv.x - uv1.x : v_uv.y - uv1.y;
	float d2 = horizontal ? uv2.x - v_uv.x : uv2.y - v_uv.y;
	bool nearer1 = d1 < d2;
	float offset = -min(d1, d2) / (d1 + d2) + 0.5;
	// Blend only from the end whose luma change agrees with this pixel's side.
	bool centreDarker = lC < lAvg;
	if (((nearer1 ? end1 : end2) < 0.0) == centreDarker) {
		offset = 0.0;
	}

	// Single-pixel detail: blend by its contrast with the 3x3 average.
	float lAll = (2.0 * (lDU + lLR) + lLeft + lRight) / 12.0;
	float sub = clamp(abs(lAll - lC) / range, 0.0, 1.0);
	sub = (-2.0 * sub + 3.0) * sub * sub;
	offset = max(offset, sub * sub * SUBPIXEL);

	vec2 final = v_uv;
	if (horizontal) final.y += offset * stepLen; else final.x += offset * stepLen;
	fragColor = vec4(textureLod(u_ldr, final, 0.0).rgb, 1.0);
}
