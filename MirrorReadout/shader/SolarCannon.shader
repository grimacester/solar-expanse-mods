// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The solar cannon's own surfaces (Realistic Mirrors and Shades 1.18.0): panels, glowing fins, muzzles and windows. The game's scene has one light
// and nothing bright to reflect, so the panels' sheen and the glow are worked out here.
Shader "SolarExpanseMods/SolarCannon"
{
	Properties
	{
		_MainTex ("Texture", 2D) = "white" {}
		_HasTex ("1 = the model brings a texture", Float) = 0
		_Color ("Colour", Color) = (0.5, 0.5, 0.5, 1)
		_Mode ("0 panel, 1 fin, 2 muzzle, 3 window, 4 dark back of the panels", Float) = 0
		_Heat ("Glow of the front fins, light in the front muzzle, light in the back muzzle, glow of the back fins", Vector) = (0, 0, 0, 0)
		_Sheen ("Sheen of the panels", Float) = 1
	}
	SubShader
	{
		Tags { "RenderType"="Opaque" "Queue"="Geometry" "DisableBatching"="True" }   // merged meshes have no object space, which the muzzles need
		Pass
		{
			Tags { "LightMode"="Always" }
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#include "UnityCG.cginc"
			float4 SystemCenterPosition;
			sampler2D _MainTex; float4 _Color, _Heat; float _HasTex, _Mode, _Sheen;
			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
			struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; float3 n : TEXCOORD1; float2 uv : TEXCOORD2; float3 op : TEXCOORD3; };
			v2f vert (appdata v)
			{
				v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz; o.op = v.vertex.xyz;
				o.n = UnityObjectToWorldNormal(v.normal); o.uv = v.uv; return o;
			}
			// A line of half width w round x = 0, 1, 2 ...: fades to its average when it gets thinner than a pixel
			float grid (float x, float w) { float f = max(fwidth(x), 1e-5), d = abs(frac(x + 0.5) - 0.5); return saturate((w - d) / f + 0.5) * saturate(1.5 - f * 1.5) + 2 * w * saturate(f * 1.5 - 0.5); }
			float4 frag (v2f i) : SV_Target
			{
				float3 n = normalize(i.n), toEye = normalize(_WorldSpaceCameraPos - i.wp), s = normalize(SystemCenterPosition.xyz - i.wp);
				float lit = 0.12 + 0.88 * saturate(dot(n, s));
				float3 tex = tex2D(_MainTex, i.uv).rgb;
				if (_Mode < 0.5)
				{
					float3 c;
					if (_HasTex > 0.5) c = tex * _Color.rgb;
					else
					{
						float edge = abs(i.uv.x - 0.5) * 2;
						c = _Color.rgb * (0.85 + 0.35 * edge * edge);
						c = lerp(c, c * 2.1, 0.55 * max(grid(i.uv.x * 6, 0.035), grid(i.uv.y * 48, 0.035)));
						c = lerp(c, c * 0.35, saturate((0.045 - abs(i.uv.x - 0.5)) / max(fwidth(i.uv.x), 1e-5) + 0.5));   // the middle rib
					}
					// each sheet leans a hair differently, so the sheen is not one flat tone
					float2 id = floor(i.op.xy / float2(0.2, 2.08));
					float2 j = frac(sin(float2(dot(id, float2(12.99, 78.23)), dot(id, float2(39.35, 11.13)))) * 43758.5) - 0.5;
					float3 m = normalize(n + 0.05 * (normalize(unity_ObjectToWorld._m00_m10_m20) * j.x + normalize(unity_ObjectToWorld._m01_m11_m21) * j.y));
					float a = degrees(acos(clamp(dot(reflect(-toEye, m), s), -1, 1)));
					return float4(c * lit + float3(1, 0.93, 0.82) * _Sheen * (0.22 * exp(-a / 9) + 0.07 * exp(-a / 35)), 1);
				}
				if (_Mode < 1.5)
				{
					// hot at the barrel, cooler outward
					float heat = i.op.z > 0 ? _Heat.x : _Heat.w, x = saturate(i.uv.x), lum = _HasTex > 0.5 ? dot(tex, 0.333) * 2 : 1;
					float3 hot = lerp(float3(1.5, 0.80, 0.22), float3(1.15, 0.26, 0.03), smoothstep(0, 0.45, x)); hot = lerp(hot, float3(0.42, 0.03, 0.01), smoothstep(0.35, 1, x));
					float3 cold = (_HasTex > 0.5 ? tex : 1) * _Color.rgb * lit;
					return float4(cold * (1 - 0.6 * saturate(heat)) + hot * heat * (0.55 + 0.45 * lum), 1);
				}
				if (_Mode < 2.5)
				{
					float h = i.op.z > 0 ? _Heat.y : _Heat.z;
					return float4(float3(0.02, 0.022, 0.028) + 0.12 * pow(1 - saturate(dot(n, toEye)), 3) + float3(2.2, 1.55, 0.62) * h, 1);
				}
				if (_Mode > 3.5) return float4((_HasTex > 0.5 ? tex : 1) * _Color.rgb * (0.75 + 0.5 * frac(sin(floor(i.op.x * 5) * 12.99 + floor(i.op.y / 2.08) * 78.23) * 43758.5)), 1);   // the sheets differ a hair
				return float4(_Color.rgb * (_HasTex > 0.5 ? tex : 1), 1);
			}
			ENDCG
		}
	}
	Fallback Off
}
