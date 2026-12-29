// Part of Solar Expanse mods by grimacester: https://github.com/grimacester/solar-expanse-mods (MIT License)
// The mirror film of the orbital mirrors (Realistic Mirrors and Shades 1.16.0). The game's scene has nothing bright to reflect but its one
// light, so a Standard metal comes out black. This works out what each flat sheet sees: the Sun (a hard flash), its glare, the planet, or a
// faint silver sky.
Shader "SolarExpanseMods/MirrorSheet"
{
	Properties
	{
		_Silver ("Sky seen in the film", Color) = (0.21, 0.27, 0.38, 1)
		_SunColor ("Sun", Color) = (1, 0.95, 0.86, 1)
		_Flash ("Flash brightness", Float) = 1.6
		_SunDeg ("Drawn half width of the Sun, degrees", Float) = 3
		_Pattern ("How the sheets are set: 0 woven, 1 stripes, 2 wave", Float) = 0
		_PlanetTex ("The planet as seen from the Sun", 2D) = "gray" {}
		_PlanetRight ("Right of that picture (world), 1 = there is one", Vector) = (0, 0, 0, 0)
		_PlanetUp ("Up of that picture (world)", Vector) = (0, 0, 0, 0)
		_Glare ("Glare round the Sun", Float) = 0.3
		_Lamp ("1 = a lamp, glows in the sky colour; 2 = its dot in the distance", Float) = 0
		_Cull ("Cull", Float) = 2
		_Dot ("Dot size, half width in pixels at 1080 lines", Float) = 1
		_PlanetColor ("Planet", Color) = (0.45, 0.40, 0.36, 1)
		_Planet ("Planet centre from this mirror (world), radius", Vector) = (0, 0, 0, 0)
	}
	SubShader
	{
		Tags { "RenderType"="Opaque" "Queue"="Geometry" }
		Pass
		{
			Tags { "LightMode"="Always" }
			Cull [_Cull]
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#include "UnityCG.cginc"
			float4 SystemCenterPosition;
			float4 _Silver, _SunColor, _PlanetColor, _Planet, _PlanetRight, _PlanetUp;
			sampler2D _PlanetTex;
			float _Flash, _SunDeg, _Glare, _Pattern, _Lamp, _Dot;
			// TEXCOORD2 = the sheet's middle and the angle it has in the model; TEXCOORD3 = its turning axis and its number
			struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float4 mid : TEXCOORD2; float4 turn : TEXCOORD3; };
			struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; float3 n : TEXCOORD1; };
			float3 about (float3 v, float3 k, float t) { float sn, cs; sincos(t, sn, cs); return v * cs + cross(k, v) * sn + k * dot(k, v) * (1 - cs); }
			v2f vert (appdata v)
			{
				v2f o;
				// Every sheet is flat in the frame first (the model has its own angles, which look random), then turned by the pattern.
				float3 n = v.normal, k = v.turn.xyz, q = v.vertex.xyz;
				if (_Lamp < 0.5 && dot(k, k) > 0.25)
				{
					k = normalize(k);
					bool upright = abs(k.y) > abs(k.x);
					float3 m = v.mid.xyz;
					// column and row; in the tapered ends the sheets lie on their side, so there the column counts away from the middle
					float col = upright ? floor((m.x + 4) * 5) : floor((abs(m.y) - 3) * 5), row = upright ? floor((m.y + 3) * 0.5) : floor((m.x + 4) * 0.5);
					float p = fmod(col + (_Pattern < 0.5 ? row : 0) + 3.01, 3) - 1; p = clamp(round(p), -1, 1);                 // -1, 0, 1 and again
					float aside = abs(p) < 0.5 ? (fmod(floor(col / 3 + 0.01) + 0.01, 2) < 1 ? 11 : -11) : 0;   // the middle one also looks to a side, left and right in turn
					if (_Pattern > 1.5) { float ph = upright ? m.x * 1.75 + m.y * 0.55 : (abs(m.y) - 3) * 2.8 + m.x * 0.2; p = sin(ph); aside = 10 * cos(ph); }   // a smooth wave
					float side = upright ? sign(k.y) : -sign(k.x);
					q = m + about(q - m, k, radians(v.mid.w));
					n = about(n, k, radians(v.mid.w));
					float3 flat0 = n;
					q = m + about(q - m, k, radians(8 * p * side));
					n = about(n, k, radians(8 * p * side));
					// What the film shows is set for the player, not for the planet. With the Sun behind the camera a sheet that leans about 14
					// degrees outward throws the Sun back and one that leans a little inward shows the planet: so of the three angles one flashes,
					// one shows the planet and one flashes for a camera farther to the side. The frame's own bow and a small step from row to row make
					// the sparks wander across the mirror when the camera moves.
					if (flat0.z > 0)
					{
						float ax = degrees(atan2(flat0.x, flat0.z)) * 0.45 + aside, ay = 5.25 + 9.25 * p + 7 * (1 - abs(p)) + (upright ? 2.5 * (row - 1) : 0.25 * (col - 11));
						n = normalize(float3(tan(radians(ax)), tan(radians(ay)), 1));
					}
				}
				o.pos = UnityObjectToClipPos(float4(q, 1));
				o.wp = mul(unity_ObjectToWorld, float4(q, 1)).xyz;
				o.n = UnityObjectToWorldNormal(n);
				if (_Lamp > 1.5)
				{
					// a dot for a lamp seen from afar: a small square of fixed size on screen, just in front of the lamp
					float3 eye = _WorldSpaceCameraPos - o.wp; float far = length(eye), pix = far * 2 / (abs(unity_CameraProjection._m11) * 1080);
					o.wp += eye / far * 0.03 * length(float3(unity_ObjectToWorld._m00, unity_ObjectToWorld._m10, unity_ObjectToWorld._m20));
					o.wp += (UNITY_MATRIX_V[0].xyz * v.turn.x + UNITY_MATRIX_V[1].xyz * v.turn.y) * pix * _Dot * saturate(8 * dot(UnityObjectToWorldNormal(v.normal), eye / far));   // only from behind, where the lamps are
					o.pos = mul(UNITY_MATRIX_VP, float4(o.wp, 1));
				}
				return o;
			}
			float4 frag (v2f i) : SV_Target
			{
				float3 n = normalize(i.n), toEye = normalize(_WorldSpaceCameraPos - i.wp), s = normalize(SystemCenterPosition.xyz - i.wp);
				float3 r = reflect(-toEye, n);
				// sky: uneven on purpose, so neighbouring sheets, which look at different parts of it, differ a little
				float w = sin(dot(r, float3(5.1, 2.3, -3.7))) * sin(dot(r, float3(-2.9, 6.3, 4.1)) + 1.3);
				float3 c = _Silver.rgb * (1 + 0.45 * w);
				float a = degrees(acos(clamp(dot(r, s), -1, 1)));
				// far away a sheet is thinner than a pixel: make its flash brighter by as much, so it still shows as a spark
				float px = 0.2 * length(float3(unity_ObjectToWorld._m00, unity_ObjectToWorld._m10, unity_ObjectToWorld._m20)) * unity_CameraProjection._m11 * 0.5 * _ScreenParams.y / distance(_WorldSpaceCameraPos, i.wp);
				float far = clamp(3.5 / max(px, 0.01), 1, 2.5);
				if (_Lamp > 0) return float4(_Silver.rgb, 1);
				float3 sun = _SunColor.rgb * (_Flash * far * (1 - smoothstep(_SunDeg * 0.7, _SunDeg, a)) + _Glare * exp(-a / 8) + _Glare * 0.35 * exp(-a / 35));
				// planet
				if (_Planet.w > 0)
				{
					float3 oc = i.wp - (float3(unity_ObjectToWorld._m03, unity_ObjectToWorld._m13, unity_ObjectToWorld._m23) + _Planet.xyz);
					float b = dot(oc, r), R2 = _Planet.w * _Planet.w, d = b * b - dot(oc, oc) + R2;
					if (d > 0 && b < 0)
					{
						float3 pn = normalize(oc + r * (-b - sqrt(d)));
						float3 p = _PlanetColor.rgb * (0.30 + 0.75 * saturate(dot(pn, s)));
						// the planet's day side as it looks now, on both sides of it: a mirror that shows the dark half would only be black
						if (_PlanetRight.w > 0.5) p = tex2Dlod(_PlanetTex, float4(0.5 + 0.36 * float2(dot(pn, _PlanetRight.xyz), dot(pn, _PlanetUp.xyz)), 0, 0.5)).rgb * (1.0 + 0.35 * saturate(dot(pn, s)));
						p = max(0, lerp(dot(p, float3(0.3, 0.59, 0.11)), p, 1.4)) * 1.15;   // a little stronger than life
						float edge = smoothstep(0, 0.06, d / R2);
						c = lerp(c, p, edge); sun *= 1 - edge;
					}
				}
				return float4(c + sun, 1);
			}
			ENDCG
		}
	}
	Fallback Off
}
