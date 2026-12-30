// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Light without a surface (Realistic Mirrors and Shades 1.18.0): the solar cannon's beam, which fades out after two barrel lengths, and the short
// blue flashes of its station-keeping thrusters. All thrusters of a cannon are one mesh; which of them fires and when is worked out here.
Shader "SolarExpanseMods/CannonLight"
{
	Properties
	{
		_Kind ("0 beam, 1 thrusters, 2 spotlights", Float) = 0
		_Power ("Brightness", Float) = 1
		_Length ("Length, model units", Float) = 6
		_Width ("Half width, model units", Float) = 0.24
		_Seed ("Of this cannon, 0 to 1", Float) = 0
		_Every ("Seconds between bursts of a cannon", Float) = 3
	}
	SubShader
	{
		Tags { "RenderType"="Transparent" "Queue"="Transparent+20" "IgnoreProjector"="True" "DisableBatching"="True" }
		Pass
		{
			Tags { "LightMode"="Always" }
			Blend One One ZWrite Off Cull Off
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#include "UnityCG.cginc"
			float _Kind, _Power, _Length, _Width, _Seed, _Every, _SeCannonClock;
			// TEXCOORD0 = side (-1, 1), how far along (0, 1); TEXCOORD1 = number of the thruster, 1 = its round glow
			struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float2 what : TEXCOORD1; };
			struct v2f { float4 pos : SV_POSITION; float3 uv : TEXCOORD0; float power : TEXCOORD1; };
			float rnd (float a, float b) { return frac(sin(a * 12.9898 + b * 78.233 + _Seed * 37.719) * 43758.5453); }
			v2f vert (appdata v)
			{
				v2f o; float power = _Power;
				if (_Kind > 0.5 && _Kind < 1.5)
				{
					float t = _SeCannonClock / _Every + _Seed * 7, k = floor(t); t = frac(t) * _Every;
					k = fmod(k, 997);
					float start = 0.9 * rnd(v.what.x + 3, k), on = step(rnd(k, v.what.x), 0.2);   // four of twenty on average
					power *= on * smoothstep(start, start + 0.05, t) * (1 - smoothstep(start + 0.3, start + 0.8, t));
				}
				float3 at = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)).xyz, axis = mul((float3x3)unity_ObjectToWorld, float3(0, 0, _Kind > 0.5 ? -1 : 1));
				float size = length(axis); axis /= size;
				float3 eye = _WorldSpaceCameraPos - at; float far = length(eye), pix = far * 2 / (abs(unity_CameraProjection._m11) * _ScreenParams.y);
				float round = _Kind > 0.5 ? v.what.y : 0, want = _Width * size * (round > 0.5 ? 2.4 : 1 + 0.35 * v.uv.y), w = max(want, pix * (round > 0.5 ? (_Kind > 1.5 ? 1.6 : 2.6) : 1));
				if (round > 0.5) at += (UNITY_MATRIX_V[0].xyz * v.uv.x + UNITY_MATRIX_V[1].xyz * (v.uv.y * 2 - 1)) * w;
				else
				{
					at += axis * _Length * size * v.uv.y;
					float3 side = cross(axis, _WorldSpaceCameraPos - at); side /= max(length(side), 1e-6);
					at += side * v.uv.x * w; power *= sqrt(want / w);   // thinner than a pixel: drawn one pixel wide, but fainter
				}
				o.pos = power > 0.002 ? mul(UNITY_MATRIX_VP, float4(at, 1)) : float4(2, 2, 2, 1);
				o.uv = float3(v.uv, round); o.power = power; return o;
			}
			float4 frag (v2f i) : SV_Target
			{
				if (i.uv.z > 0.5) { float r = length(float2(i.uv.x, i.uv.y * 2 - 1)); float g = saturate(1 - r); if (_Kind > 1.5) return float4((float3(1.0, 0.90, 0.70) * g * g * 0.7 + g * g * g * g * 1.2) * i.power, 1); return float4(float3(0.25, 0.50, 1.0) * g * g * 0.9 * i.power + g * g * g * g * g * g * 0.8 * i.power, 1); }
				float x = i.uv.x * i.uv.x, end = 1 - i.uv.y, fade = end * end * (0.4 + 0.6 * end);
				float glow = exp(-x * 5) - 0.0067, core = exp(-x * 26);
				float3 c = _Kind > 0.5 ? float3(0.20, 0.45, 1.0) * glow + float3(0.6, 0.8, 1.0) * core * 0.6 : float3(1.0, 0.62, 0.16) * glow * 0.75 + float3(1.0, 0.90, 0.62) * core * 0.9;
				return float4(max(0, c * fade * i.power), 1);
			}
			ENDCG
		}
	}
	Fallback Off
}
