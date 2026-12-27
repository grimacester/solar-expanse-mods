// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// Floating city: the churned trail it leaves in the clouds, like a boat in a swamp. Only makes the planet's own picture
// lighter or darker, so it always has the planet's colours, day and night. The pattern stays put while the city moves on.
Shader "Grimacester/FloatingCityTrail"
{
	Properties { _Amount ("Strength", Float) = 0.7 }
	SubShader
	{
		Tags { "Queue"="Transparent-475" "RenderType"="Transparent" "IgnoreProjector"="True" }
		Pass
		{
			// result = 2 x layer x planet
			Blend DstColor SrcColor, Zero One
			ZWrite Off ZTest LEqual Offset -2, -2 Cull Back
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#include "FloatingCity.cginc"
			float _Amount; float4 _Cities[6]; int _CityCount;
			struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float edge : TEXCOORD1; };
			// uv: city widths across (x) and behind the middle of the group (y); colour.r: 0 at the patch's rim
			v2f vert (appdata_full v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord.xy; o.edge = v.color.r; return o; }
			float4 frag (v2f i) : SV_Target
			{
				float X = i.uv.x, D = i.uv.y, flow = _FCClock.y, t = _FCClock.z, calm = 1, collar = 0;
				for (int k = 0; k < 6; k++)
				{
					if (k >= _CityCount) break;
					float d = D + _Cities[k].y, x = X - _Cities[k].x - 0.22 * sin(1.25 * (d - flow) + _Cities[k].x * 3) * smoothstep(0.4, 4, d);
					float w = 0.42 + 0.30 * sqrt(max(d, 0));
					calm *= 1 - smoothstep(-0.55, 0.25, d) * exp(-1.3 * x * x / (w * w)) * exp(-max(d, 0) / 8);
					float2 c = float2(X - _Cities[k].x, d); float r = (length(c) - 0.60) / 0.30;
					collar = max(collar, exp(-r * r));      // mist gathered around each city, the same wisps that lie over its petals
				}
				float E = (1 - calm) * i.edge;
				collar *= i.edge;
				if (E + collar < 0.004) return 0.5;
				float2 q = float2(X * 1.15, (D - flow) * 0.8);
				q += 2.6 * float2(Fbm(q + float2(t * 0.4, 3.1), 4) - 0.5, Fbm(q + float2(8.3, 1.7 - t * 0.4), 4) - 0.5);
				float2 b = float2(Fbm(q * 1.7 + float2(4, 0), 4) - 0.5, Fbm(q * 1.7 + float2(0, 9), 4) - 0.5);
				float fold = 1 - abs(2 * Fbm(q * 1.5 + 1.5 * b, 5) - 1) * 2.2;
				float m = clamp(1 + _Amount * _FCLight.w * E * (0.55 * fold + 0.7 * (b.x + b.y) - 0.30), 0.45, 1.5);
				if (collar > 0.004) 
				{
					float puff = Mist(float2(X, -D));
					m = clamp(m + _FCLight.w * collar * (0.12 * puff - 0.03 + 0.36 * (puff - Mist(float2(X + 0.05, 0.05 - D)))), 0.45, 1.6);
				}
				return float4(m.xxx * 0.5, 1);
			}
			ENDCG
		}
	}
	Fallback Off
}
