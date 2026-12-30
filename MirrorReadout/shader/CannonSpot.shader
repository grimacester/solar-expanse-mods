// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Spotlights on the solar cannon's gun (Realistic Mirrors and Shades 1.18.0). Drawn over the gun, its fins and rings a second time and added, so the
// model's own material stays as it is and no real lights are needed. Four lamps sit on the back (outer ring of the radiators) and
// follow the back barrel; the front one gets no lamps.
// 1.19.0, the same trick for heat: kind 1 = the glow of the fins and of the radiator ring falling on the back of the panels and on the frame,
// kind 2 = the radiator ring glowing.
Shader "SolarExpanseMods/CannonSpot"
{
	Properties
	{
		_MainTex ("Texture", 2D) = "white" {}
		_Color ("Colour", Color) = (1, 1, 1, 1)
		_Kind ("0 spotlights on the gun, 1 light of the hot fins and ring, 2 glow of the ring", Float) = 0
		_Power ("Brightness", Float) = 1
		_Hot ("Heat of the front fins, back fins, radiator ring", Vector) = (0, 0, 0, 0)
		_Turn ("Sine and cosine of the yaw, sine and cosine of the pitch", Vector) = (0, 1, 0, 1)
		_Aim ("The same of the gun, for the rings, which only turn with the yaw", Vector) = (0, 1, 0, 1)
		_Back ("Lamps on the back: x, y, z, model units", Vector) = (2.0683, 2.0683, -0.13, 0)
	}
	SubShader
	{
		Tags { "RenderType"="Opaque" "Queue"="Geometry+10" "IgnoreProjector"="True" "DisableBatching"="True" }
		Pass
		{
			Tags { "LightMode"="Always" }
			Blend One One ZWrite Off ZTest LEqual
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#include "UnityCG.cginc"
			sampler2D _MainTex; float4 _Color, _Turn, _Aim, _Back, _Hot; float _Power, _Kind;
			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
			struct v2f { float4 pos : SV_POSITION; float3 p : TEXCOORD0; float3 n : TEXCOORD1; float2 uv : TEXCOORD2; };
			// from the turned part to the cannon as a whole: Unity's Euler(0, yaw, 0) * Euler(pitch, 0, 0)
			float3 turned (float3 v, float4 t) { v = float3(v.x, v.y * t.w - v.z * t.z, v.y * t.z + v.z * t.w); return float3(v.x * t.y + v.z * t.x, v.y, v.z * t.y - v.x * t.x); }
			v2f vert (appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.p = turned(v.vertex.xyz, _Turn); o.n = turned(v.normal, _Turn); o.uv = v.uv; return o; }
			float4 frag (v2f i) : SV_Target
			{
				float3 n = normalize(i.n); float sum = 0;
				if (_Kind > 1.5)
				{
					// plates run from 1.17 to 2.92 out from the middle, hottest inside; the pipes in the texture stand out
					float lum = dot(tex2D(_MainTex, i.uv).rgb, 0.333) * 2, r = saturate((length(i.p.xy) - 1.1) / 1.9);
					return float4(lerp(float3(1.35, 0.42, 0.08), float3(0.85, 0.12, 0.02), r) * _Hot.z * (0.45 + 0.7 * lum) * _Power, 1);
				}
				if (_Kind > 0.5)
				{
					// the fins as three glowing points along each barrel; a barrel lights only its own side of the panels
					float3 axis = turned(float3(0, 0, 1), _Aim), c = 0;
					for (int s = 0; s < 6; s++)
					{
						float end = s < 3 ? 1 : -1, heat = s < 3 ? _Hot.x : _Hot.y; int j = s < 3 ? s : s - 3;
						float3 at = axis * end * (1.3 + 0.7 * j), to = at - i.p; float d2 = dot(to, to);
						c += float3(1.0, 0.36, 0.08) * heat * step(-0.05, end * i.p.z) * saturate(dot(n, to) / sqrt(d2)) * (1.75 - 0.3 * j) / (d2 + 0.35);
					}
					// the ring lies flat on the back: a halo inside and outside of it, a little stronger next to each of its 16 plates
					float r = length(i.p.xy), off = max(max(r - 2.95, 1.15 - r), 0), near = 1 / (1 + off * off / 0.16);
					float plates = 1 + 0.3 * near * cos(16 * (atan2(i.p.y, i.p.x) - radians(11.25)));
					c += float3(1.0, 0.24, 0.045) * _Hot.z * near * plates * saturate(0.35 - 0.65 * n.z) * step(i.p.z, 0.02) * 0.55;
					return float4(c * _Color.rgb * _Power, 1);
				}
				float3 lamp = _Back.xyz, aim = turned(float3(0, 0, -1.75), _Aim);
				for (int k = 0; k < 4; k++)
				{
					float3 at = lamp * float3(k < 2 ? 1 : -1, (k & 1) ? 1 : -1, 1), to = at - i.p; float d2 = dot(to, to); to /= sqrt(d2);
					float cone = smoothstep(0.80, 0.97, dot(-to, normalize(aim - at)));
					sum += saturate(dot(n, to)) * cone * 5.5 / (d2 + 1.5);
				}
				float3 c = tex2D(_MainTex, i.uv).rgb * _Color.rgb * float3(1, 0.96, 0.88) * sum * _Power * smoothstep(0.02, 0.25, -i.p.z);
				return float4(c, 1);
			}
			ENDCG
		}
	}
	Fallback Off
}
