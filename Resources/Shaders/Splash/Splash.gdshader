shader_type canvas_item;

instance uniform float progress : hint_range(0.0, 1.0) = 0.0;
uniform vec3 color : source_color = vec3(0.894, 0.894, 0.894);

void fragment() {
	float d = (UV.x) * 0.7 + UV.y * 0.3;
	float value = step(progress, d);
	COLOR = vec4(color, value);
}
