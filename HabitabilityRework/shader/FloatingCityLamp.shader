// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Floating city: blinking lamps on the pads and the mast. A soft dot that never gets smaller than a few pixels. Blinks in
// real time, whatever the game speed.
Shader "Grimacester/FloatingCityLamp"
{
	Properties { _Color ("Colour", Color) = (1,0.12,0.06,1) }
	SubShader
	{
		Tags { "Queue"="Transparent-450" "RenderType"="Transparent" "IgnoreProjector"="True" }
		Pass
		{
			Blend One One, Zero One ZWrite Off ZTest LEqual Cull Off
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#include "FloatingCity.cginc"
			float4 _Color;
			struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float on : TEXCOORD1; };
			// vertex = the lamp's middle; uv = corner (-1..1); uv2 = seconds per blink, offset; colour.r = size in city widths, .g = smallest size / 20 pixels
			v2f vert (appdata_full v)
			{
				v2f o;
				float3 wp = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)).xyz;
				float dist = length(_WorldSpaceCameraPos - wp);
				wp += normalize(_WorldSpaceCameraPos - wp) * min(0.02 * _FCLight.z, 0.5 * dist);   // just in front of what it stands on
				o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1));
				float pix = max(v.color.g * 20, v.color.r * _FCLight.z * abs(UNITY_MATRIX_P[1][1]) * _ScreenParams.y * 0.5 / max(o.pos.w, 1e-5));
				o.pos.xy += v.texcoord.xy * pix * 2 / _ScreenParams.xy * o.pos.w;
				o.uv = v.texcoord.xy;
				float p = frac(_FCClock.x / max(v.texcoord1.x, 0.1) + v.texcoord1.y);
				o.on = smoothstep(0, 0.05, p) * (1 - smoothstep(0.22, 0.42, p)) * lerp(1, 0.55, Daylight(wp)) * ClearOfClouds(wp);
				return o;
			}
			float4 frag (v2f i) : SV_Target
			{
				float r = dot(i.uv, i.uv), glow = saturate(1 - r); glow *= glow;
				float core = saturate(1 - r * 12);
				return float4((_Color.rgb * glow * 0.8 + core * lerp(_Color.rgb, 1, 0.6)) * i.on, 0);
			}
			ENDCG
		}
	}
	Fallback Off
}
