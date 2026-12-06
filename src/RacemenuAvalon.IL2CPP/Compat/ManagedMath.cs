// IL2CPP build only: managed copies of Unity's math value types.
//
// In the IL2CPP interop every UnityEngine.Vector3 / Vector2 / Vector4 / Matrix4x4 operator, constructor and Mathf
// function is an il2cpp_runtime_invoke into the game (plus a boxed return value), i.e. ~100x slower than plain C#.
// BepInEx unstripping does not change that (it only restores methods the game build removed).
// These types live in namespace RacemenuAvalon, so all mod code (RacemenuAvalon.*) binds `Vector3`, `Mathf`, ... to them
// before UnityEngine's; implicit conversions handle the Unity API boundaries. Semantics follow UnityCsReference.

using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UVector2 = UnityEngine.Vector2;
using UVector3 = UnityEngine.Vector3;
using UVector4 = UnityEngine.Vector4;
using UMatrix4x4 = UnityEngine.Matrix4x4;

namespace RacemenuAvalon;

public static class Mathf
{
    public const float PI = (float)Math.PI;
    public const float Infinity = float.PositiveInfinity;
    public const float NegativeInfinity = float.NegativeInfinity;
    public const float Deg2Rad = PI * 2f / 360f;
    public const float Rad2Deg = 1f / Deg2Rad;
    public static readonly float Epsilon = float.Epsilon;

    public static float Sin(float f) => (float)Math.Sin(f);
    public static float Cos(float f) => (float)Math.Cos(f);
    public static float Tan(float f) => (float)Math.Tan(f);
    public static float Asin(float f) => (float)Math.Asin(f);
    public static float Acos(float f) => (float)Math.Acos(f);
    public static float Atan(float f) => (float)Math.Atan(f);
    public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
    public static float Sqrt(float f) => (float)Math.Sqrt(f);
    public static float Abs(float f) => Math.Abs(f);
    public static int Abs(int value) => Math.Abs(value);

    public static float Min(float a, float b) => a < b ? a : b;
    public static float Min(params float[] values)
    {
        int len = values.Length;
        if (len == 0) return 0;
        float m = values[0];
        for (int i = 1; i < len; i++) if (values[i] < m) m = values[i];
        return m;
    }
    public static int Min(int a, int b) => a < b ? a : b;
    public static int Min(params int[] values)
    {
        int len = values.Length;
        if (len == 0) return 0;
        int m = values[0];
        for (int i = 1; i < len; i++) if (values[i] < m) m = values[i];
        return m;
    }
    public static float Max(float a, float b) => a > b ? a : b;
    public static float Max(params float[] values)
    {
        int len = values.Length;
        if (len == 0) return 0;
        float m = values[0];
        for (int i = 1; i < len; i++) if (values[i] > m) m = values[i];
        return m;
    }
    public static int Max(int a, int b) => a > b ? a : b;
    public static int Max(params int[] values)
    {
        int len = values.Length;
        if (len == 0) return 0;
        int m = values[0];
        for (int i = 1; i < len; i++) if (values[i] > m) m = values[i];
        return m;
    }

    public static float Pow(float f, float p) => (float)Math.Pow(f, p);
    public static float Exp(float power) => (float)Math.Exp(power);
    public static float Log(float f, float p) => (float)Math.Log(f, p);
    public static float Log(float f) => (float)Math.Log(f);
    public static float Log10(float f) => (float)Math.Log10(f);
    public static float Ceil(float f) => (float)Math.Ceiling(f);
    public static float Floor(float f) => (float)Math.Floor(f);
    public static float Round(float f) => (float)Math.Round(f);
    public static int CeilToInt(float f) => (int)Math.Ceiling(f);
    public static int FloorToInt(float f) => (int)Math.Floor(f);
    public static int RoundToInt(float f) => (int)Math.Round(f);
    public static float Sign(float f) => f >= 0f ? 1f : -1f;

    public static float Clamp(float value, float min, float max)
    {
        if (value < min) value = min;
        else if (value > max) value = max;
        return value;
    }
    public static int Clamp(int value, int min, int max)
    {
        if (value < min) value = min;
        else if (value > max) value = max;
        return value;
    }
    public static float Clamp01(float value)
    {
        if (value < 0f) return 0f;
        if (value > 1f) return 1f;
        return value;
    }

    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
    public static float LerpAngle(float a, float b, float t)
    {
        float delta = Repeat(b - a, 360);
        if (delta > 180) delta -= 360;
        return a + delta * Clamp01(t);
    }
    public static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;

    public static float MoveTowards(float current, float target, float maxDelta)
    {
        if (Abs(target - current) <= maxDelta) return target;
        return current + Sign(target - current) * maxDelta;
    }
    public static float MoveTowardsAngle(float current, float target, float maxDelta)
    {
        float deltaAngle = DeltaAngle(current, target);
        if (-maxDelta < deltaAngle && deltaAngle < maxDelta) return target;
        target = current + deltaAngle;
        return MoveTowards(current, target, maxDelta);
    }

    public static float SmoothStep(float from, float to, float t)
    {
        t = Clamp01(t);
        t = -2.0F * t * t * t + 3.0F * t * t;
        return to * t + from * (1F - t);
    }

    public static float Gamma(float value, float absmax, float gamma)
    {
        bool negative = value < 0F;
        float absval = Abs(value);
        if (absval > absmax) return negative ? -absval : absval;
        float result = Pow(absval / absmax, gamma) * absmax;
        return negative ? -result : result;
    }

    public static bool Approximately(float a, float b) =>
        Abs(b - a) < Max(0.000001f * Max(Abs(a), Abs(b)), Epsilon * 8);

    public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed)
        => SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, UnityEngine.Time.deltaTime);
    public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime)
        => SmoothDamp(current, target, ref currentVelocity, smoothTime, Infinity, UnityEngine.Time.deltaTime);
    public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
    {
        smoothTime = Max(0.0001F, smoothTime);
        float omega = 2F / smoothTime;
        float x = omega * deltaTime;
        float exp = 1F / (1F + x + 0.48F * x * x + 0.235F * x * x * x);
        float change = current - target;
        float originalTo = target;
        float maxChange = maxSpeed * smoothTime;
        change = Clamp(change, -maxChange, maxChange);
        target = current - change;
        float temp = (currentVelocity + omega * change) * deltaTime;
        currentVelocity = (currentVelocity - omega * temp) * exp;
        float output = target + (change + temp) * exp;
        if (originalTo - current > 0.0F == output > originalTo)
        {
            output = originalTo;
            currentVelocity = (output - originalTo) / deltaTime;
        }
        return output;
    }
    public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
    {
        target = current + DeltaAngle(current, target);
        return SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, deltaTime);
    }
    public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime)
        => SmoothDampAngle(current, target, ref currentVelocity, smoothTime, Infinity, UnityEngine.Time.deltaTime);

    public static float Repeat(float t, float length) => Clamp(t - Floor(t / length) * length, 0.0f, length);
    public static float PingPong(float t, float length)
    {
        t = Repeat(t, length * 2F);
        return length - Abs(t - length);
    }
    public static float DeltaAngle(float current, float target)
    {
        float delta = Repeat(target - current, 360.0F);
        if (delta > 180.0F) delta -= 360.0F;
        return delta;
    }

    public static bool IsPowerOfTwo(int value) => (value & (value - 1)) == 0;
    public static int NextPowerOfTwo(int value) => UnityEngine.Mathf.NextPowerOfTwo(value);
    public static int ClosestPowerOfTwo(int value) => UnityEngine.Mathf.ClosestPowerOfTwo(value);
    public static float GammaToLinearSpace(float value) => UnityEngine.Mathf.GammaToLinearSpace(value);
    public static float LinearToGammaSpace(float value) => UnityEngine.Mathf.LinearToGammaSpace(value);
    public static float PerlinNoise(float x, float y) => UnityEngine.Mathf.PerlinNoise(x, y);
    public static ushort FloatToHalf(float val) => UnityEngine.Mathf.FloatToHalf(val);
    public static float HalfToFloat(ushort val) => UnityEngine.Mathf.HalfToFloat(val);
}

[StructLayout(LayoutKind.Sequential)]
public struct Vector2 : IEquatable<Vector2>, IFormattable
{
    public const float kEpsilon = 0.00001F;
    public const float kEpsilonNormalSqrt = 1e-15f;

    public float x;
    public float y;

    public Vector2(float x, float y) { this.x = x; this.y = y; }

    public float this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return x;
                case 1: return y;
                default: throw new IndexOutOfRangeException("Invalid Vector2 index!");
            }
        }
        set
        {
            switch (index)
            {
                case 0: x = value; break;
                case 1: y = value; break;
                default: throw new IndexOutOfRangeException("Invalid Vector2 index!");
            }
        }
    }

    public void Set(float newX, float newY) { x = newX; y = newY; }

    public static Vector2 Lerp(Vector2 a, Vector2 b, float t)
    {
        t = Mathf.Clamp01(t);
        return new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
    }
    public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
    public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDistanceDelta)
    {
        float toX = target.x - current.x, toY = target.y - current.y;
        float sqDist = toX * toX + toY * toY;
        if (sqDist == 0 || (maxDistanceDelta >= 0 && sqDist <= maxDistanceDelta * maxDistanceDelta)) return target;
        float dist = (float)Math.Sqrt(sqDist);
        return new Vector2(current.x + toX / dist * maxDistanceDelta, current.y + toY / dist * maxDistanceDelta);
    }
    public static Vector2 Scale(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
    public void Scale(Vector2 scale) { x *= scale.x; y *= scale.y; }
    public void Normalize()
    {
        float mag = magnitude;
        if (mag > kEpsilon) this = this / mag;
        else this = zero;
    }
    public Vector2 normalized
    {
        get
        {
            var v = new Vector2(x, y);
            v.Normalize();
            return v;
        }
    }
    public static Vector2 Reflect(Vector2 inDirection, Vector2 inNormal)
    {
        float factor = -2F * Dot(inNormal, inDirection);
        return new Vector2(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y);
    }
    public static Vector2 Perpendicular(Vector2 inDirection) => new Vector2(-inDirection.y, inDirection.x);
    public static float Dot(Vector2 lhs, Vector2 rhs) => lhs.x * rhs.x + lhs.y * rhs.y;
    public float magnitude => (float)Math.Sqrt(x * x + y * y);
    public float sqrMagnitude => x * x + y * y;
    public static float Angle(Vector2 from, Vector2 to)
    {
        float denominator = (float)Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
        if (denominator < kEpsilonNormalSqrt) return 0F;
        float dot = Mathf.Clamp(Dot(from, to) / denominator, -1F, 1F);
        return (float)Math.Acos(dot) * Mathf.Rad2Deg;
    }
    public static float SignedAngle(Vector2 from, Vector2 to)
    {
        float unsignedAngle = Angle(from, to);
        float sign = Mathf.Sign(from.x * to.y - from.y * to.x);
        return unsignedAngle * sign;
    }
    public static float Distance(Vector2 a, Vector2 b)
    {
        float diffX = a.x - b.x, diffY = a.y - b.y;
        return (float)Math.Sqrt(diffX * diffX + diffY * diffY);
    }
    public static Vector2 ClampMagnitude(Vector2 vector, float maxLength)
    {
        float sqrMag = vector.sqrMagnitude;
        if (sqrMag > maxLength * maxLength)
        {
            float mag = (float)Math.Sqrt(sqrMag);
            return new Vector2(vector.x / mag * maxLength, vector.y / mag * maxLength);
        }
        return vector;
    }
    public static float SqrMagnitude(Vector2 a) => a.x * a.x + a.y * a.y;
    public float SqrMagnitude() => x * x + y * y;
    public static Vector2 Min(Vector2 lhs, Vector2 rhs) => new Vector2(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y));
    public static Vector2 Max(Vector2 lhs, Vector2 rhs) => new Vector2(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y));
    public static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 currentVelocity, float smoothTime)
    {
        float vx = currentVelocity.x, vy = currentVelocity.y;
        var r = new Vector2(
            Mathf.SmoothDamp(current.x, target.x, ref vx, smoothTime),
            Mathf.SmoothDamp(current.y, target.y, ref vy, smoothTime));
        currentVelocity = new Vector2(vx, vy);
        return r;
    }

    public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
    public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
    public static Vector2 operator *(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
    public static Vector2 operator /(Vector2 a, Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
    public static Vector2 operator -(Vector2 a) => new Vector2(-a.x, -a.y);
    public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
    public static Vector2 operator *(float d, Vector2 a) => new Vector2(a.x * d, a.y * d);
    public static Vector2 operator /(Vector2 a, float d) => new Vector2(a.x / d, a.y / d);
    public static bool operator ==(Vector2 lhs, Vector2 rhs)
    {
        float diffX = lhs.x - rhs.x, diffY = lhs.y - rhs.y;
        return diffX * diffX + diffY * diffY < kEpsilon * kEpsilon;
    }
    public static bool operator !=(Vector2 lhs, Vector2 rhs) => !(lhs == rhs);

    // mixed with UnityEngine.Vector2 (otherwise `unityV2 + ourV2` is ambiguous)
    public static Vector2 operator +(Vector2 a, UVector2 b) => new Vector2(a.x + b.x, a.y + b.y);
    public static Vector2 operator +(UVector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
    public static Vector2 operator -(Vector2 a, UVector2 b) => new Vector2(a.x - b.x, a.y - b.y);
    public static Vector2 operator -(UVector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
    public static Vector2 operator *(Vector2 a, UVector2 b) => new Vector2(a.x * b.x, a.y * b.y);
    public static Vector2 operator *(UVector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
    public static Vector2 operator /(Vector2 a, UVector2 b) => new Vector2(a.x / b.x, a.y / b.y);
    public static Vector2 operator /(UVector2 a, Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
    public static bool operator ==(Vector2 lhs, UVector2 rhs) => lhs == (Vector2)rhs;
    public static bool operator !=(Vector2 lhs, UVector2 rhs) => !(lhs == (Vector2)rhs);
    public static bool operator ==(UVector2 lhs, Vector2 rhs) => (Vector2)lhs == rhs;
    public static bool operator !=(UVector2 lhs, Vector2 rhs) => !((Vector2)lhs == rhs);

    public static implicit operator Vector2(UVector2 v) => new Vector2(v.x, v.y);
    public static implicit operator UVector2(Vector2 v) { UVector2 r = default; r.x = v.x; r.y = v.y; return r; }
    public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
    public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0);
    // Unity's own Vector2 <-> Vector3 implicit conversions, across the managed/Unity boundary (Input.mousePosition, UIVertex.position)
    public static implicit operator Vector2(UVector3 v) => new Vector2(v.x, v.y);
    public static implicit operator UVector3(Vector2 v) { UVector3 r = default; r.x = v.x; r.y = v.y; return r; }

    public override bool Equals(object other) => other is Vector2 v && Equals(v);
    public bool Equals(Vector2 other) => x == other.x && y == other.y;
    public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2);
    public override string ToString() => ToString(null, null);
    public string ToString(string format) => ToString(format, null);
    public string ToString(string format, IFormatProvider formatProvider)
    {
        if (string.IsNullOrEmpty(format)) format = "F2";
        formatProvider ??= CultureInfo.InvariantCulture.NumberFormat;
        return string.Format("({0}, {1})", x.ToString(format, formatProvider), y.ToString(format, formatProvider));
    }

    public static Vector2 zero => new Vector2(0F, 0F);
    public static Vector2 one => new Vector2(1F, 1F);
    public static Vector2 up => new Vector2(0F, 1F);
    public static Vector2 down => new Vector2(0F, -1F);
    public static Vector2 left => new Vector2(-1F, 0F);
    public static Vector2 right => new Vector2(1F, 0F);
    public static Vector2 positiveInfinity => new Vector2(float.PositiveInfinity, float.PositiveInfinity);
    public static Vector2 negativeInfinity => new Vector2(float.NegativeInfinity, float.NegativeInfinity);
}

[StructLayout(LayoutKind.Sequential)]
public struct Vector3 : IEquatable<Vector3>, IFormattable
{
    public const float kEpsilon = 0.00001F;
    public const float kEpsilonNormalSqrt = 1e-15F;

    public float x;
    public float y;
    public float z;

    public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    public Vector3(float x, float y) { this.x = x; this.y = y; z = 0F; }

    public float this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return x;
                case 1: return y;
                case 2: return z;
                default: throw new IndexOutOfRangeException("Invalid Vector3 index!");
            }
        }
        set
        {
            switch (index)
            {
                case 0: x = value; break;
                case 1: y = value; break;
                case 2: z = value; break;
                default: throw new IndexOutOfRangeException("Invalid Vector3 index!");
            }
        }
    }

    public void Set(float newX, float newY, float newZ) { x = newX; y = newY; z = newZ; }

    public static Vector3 Lerp(Vector3 a, Vector3 b, float t)
    {
        t = Mathf.Clamp01(t);
        return new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
    }
    public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) =>
        new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
    public static Vector3 Slerp(Vector3 a, Vector3 b, float t) => UVector3.Slerp(a, b, t);
    public static Vector3 SlerpUnclamped(Vector3 a, Vector3 b, float t) => UVector3.SlerpUnclamped(a, b, t);
    public static Vector3 RotateTowards(Vector3 current, Vector3 target, float maxRadiansDelta, float maxMagnitudeDelta) =>
        UVector3.RotateTowards(current, target, maxRadiansDelta, maxMagnitudeDelta);
    public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
    {
        float toX = target.x - current.x, toY = target.y - current.y, toZ = target.z - current.z;
        float sqdist = toX * toX + toY * toY + toZ * toZ;
        if (sqdist == 0 || (maxDistanceDelta >= 0 && sqdist <= maxDistanceDelta * maxDistanceDelta)) return target;
        float dist = (float)Math.Sqrt(sqdist);
        return new Vector3(current.x + toX / dist * maxDistanceDelta, current.y + toY / dist * maxDistanceDelta, current.z + toZ / dist * maxDistanceDelta);
    }
    public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime) =>
        SmoothDamp(current, target, ref currentVelocity, smoothTime, Mathf.Infinity, UnityEngine.Time.deltaTime);
    public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed) =>
        SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, UnityEngine.Time.deltaTime);
    public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
    {
        float outputX, outputY, outputZ;
        smoothTime = Mathf.Max(0.0001F, smoothTime);
        float omega = 2F / smoothTime;
        float x = omega * deltaTime;
        float exp = 1F / (1F + x + 0.48F * x * x + 0.235F * x * x * x);
        float changeX = current.x - target.x, changeY = current.y - target.y, changeZ = current.z - target.z;
        Vector3 originalTo = target;
        float maxChange = maxSpeed * smoothTime;
        float maxChangeSq = maxChange * maxChange;
        float sqrmag = changeX * changeX + changeY * changeY + changeZ * changeZ;
        if (sqrmag > maxChangeSq)
        {
            var mag = (float)Math.Sqrt(sqrmag);
            changeX = changeX / mag * maxChange; changeY = changeY / mag * maxChange; changeZ = changeZ / mag * maxChange;
        }
        target.x = current.x - changeX; target.y = current.y - changeY; target.z = current.z - changeZ;
        float tempX = (currentVelocity.x + omega * changeX) * deltaTime;
        float tempY = (currentVelocity.y + omega * changeY) * deltaTime;
        float tempZ = (currentVelocity.z + omega * changeZ) * deltaTime;
        currentVelocity.x = (currentVelocity.x - omega * tempX) * exp;
        currentVelocity.y = (currentVelocity.y - omega * tempY) * exp;
        currentVelocity.z = (currentVelocity.z - omega * tempZ) * exp;
        outputX = target.x + (changeX + tempX) * exp;
        outputY = target.y + (changeY + tempY) * exp;
        outputZ = target.z + (changeZ + tempZ) * exp;
        float origMinusCurrentX = originalTo.x - current.x, origMinusCurrentY = originalTo.y - current.y, origMinusCurrentZ = originalTo.z - current.z;
        float outMinusOrigX = outputX - originalTo.x, outMinusOrigY = outputY - originalTo.y, outMinusOrigZ = outputZ - originalTo.z;
        if (origMinusCurrentX * outMinusOrigX + origMinusCurrentY * outMinusOrigY + origMinusCurrentZ * outMinusOrigZ > 0)
        {
            outputX = originalTo.x; outputY = originalTo.y; outputZ = originalTo.z;
            currentVelocity.x = (outputX - originalTo.x) / deltaTime;
            currentVelocity.y = (outputY - originalTo.y) / deltaTime;
            currentVelocity.z = (outputZ - originalTo.z) / deltaTime;
        }
        return new Vector3(outputX, outputY, outputZ);
    }

    public static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
    public void Scale(Vector3 scale) { x *= scale.x; y *= scale.y; z *= scale.z; }
    public static Vector3 Cross(Vector3 lhs, Vector3 rhs) => new Vector3(
        lhs.y * rhs.z - lhs.z * rhs.y,
        lhs.z * rhs.x - lhs.x * rhs.z,
        lhs.x * rhs.y - lhs.y * rhs.x);
    public static Vector3 Reflect(Vector3 inDirection, Vector3 inNormal)
    {
        float factor = -2F * Dot(inNormal, inDirection);
        return new Vector3(factor * inNormal.x + inDirection.x, factor * inNormal.y + inDirection.y, factor * inNormal.z + inDirection.z);
    }
    public static Vector3 Normalize(Vector3 value)
    {
        float mag = Magnitude(value);
        if (mag > kEpsilon) return value / mag;
        return zero;
    }
    public void Normalize()
    {
        float mag = Magnitude(this);
        if (mag > kEpsilon) this = this / mag;
        else this = zero;
    }
    public Vector3 normalized => Normalize(this);
    public static float Dot(Vector3 lhs, Vector3 rhs) => lhs.x * rhs.x + lhs.y * rhs.y + lhs.z * rhs.z;
    public static Vector3 Project(Vector3 vector, Vector3 onNormal)
    {
        float sqrMag = Dot(onNormal, onNormal);
        if (sqrMag < Mathf.Epsilon) return zero;
        float dot = Dot(vector, onNormal);
        return new Vector3(onNormal.x * dot / sqrMag, onNormal.y * dot / sqrMag, onNormal.z * dot / sqrMag);
    }
    public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 planeNormal)
    {
        float sqrMag = Dot(planeNormal, planeNormal);
        if (sqrMag < Mathf.Epsilon) return vector;
        float dot = Dot(vector, planeNormal);
        return new Vector3(vector.x - planeNormal.x * dot / sqrMag, vector.y - planeNormal.y * dot / sqrMag, vector.z - planeNormal.z * dot / sqrMag);
    }
    public static float Angle(Vector3 from, Vector3 to)
    {
        float denominator = (float)Math.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
        if (denominator < kEpsilonNormalSqrt) return 0F;
        float dot = Mathf.Clamp(Dot(from, to) / denominator, -1F, 1F);
        return (float)Math.Acos(dot) * Mathf.Rad2Deg;
    }
    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        float unsignedAngle = Angle(from, to);
        float crossX = from.y * to.z - from.z * to.y;
        float crossY = from.z * to.x - from.x * to.z;
        float crossZ = from.x * to.y - from.y * to.x;
        float sign = Mathf.Sign(axis.x * crossX + axis.y * crossY + axis.z * crossZ);
        return unsignedAngle * sign;
    }
    public static float Distance(Vector3 a, Vector3 b)
    {
        float diffX = a.x - b.x, diffY = a.y - b.y, diffZ = a.z - b.z;
        return (float)Math.Sqrt(diffX * diffX + diffY * diffY + diffZ * diffZ);
    }
    public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
    {
        float sqrmag = vector.sqrMagnitude;
        if (sqrmag > maxLength * maxLength)
        {
            float mag = (float)Math.Sqrt(sqrmag);
            float nx = vector.x / mag, ny = vector.y / mag, nz = vector.z / mag;
            return new Vector3(nx * maxLength, ny * maxLength, nz * maxLength);
        }
        return vector;
    }
    public static float Magnitude(Vector3 vector) => (float)Math.Sqrt(vector.x * vector.x + vector.y * vector.y + vector.z * vector.z);
    public float magnitude => (float)Math.Sqrt(x * x + y * y + z * z);
    public static float SqrMagnitude(Vector3 vector) => vector.x * vector.x + vector.y * vector.y + vector.z * vector.z;
    public float sqrMagnitude => x * x + y * y + z * z;
    public static Vector3 Min(Vector3 lhs, Vector3 rhs) => new Vector3(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y), Mathf.Min(lhs.z, rhs.z));
    public static Vector3 Max(Vector3 lhs, Vector3 rhs) => new Vector3(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y), Mathf.Max(lhs.z, rhs.z));
    public static void OrthoNormalize(ref Vector3 normal, ref Vector3 tangent)
    {
        UVector3 n = normal, t = tangent;
        UVector3.OrthoNormalize(ref n, ref t);
        normal = n; tangent = t;
    }

    public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
    public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
    public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
    public static bool operator ==(Vector3 lhs, Vector3 rhs)
    {
        float diffX = lhs.x - rhs.x, diffY = lhs.y - rhs.y, diffZ = lhs.z - rhs.z;
        float sqrmag = diffX * diffX + diffY * diffY + diffZ * diffZ;
        return sqrmag < kEpsilon * kEpsilon;
    }
    public static bool operator !=(Vector3 lhs, Vector3 rhs) => !(lhs == rhs);

    // mixed with UnityEngine.Vector3 (otherwise `transform.position + ourV3` is ambiguous)
    public static Vector3 operator +(Vector3 a, UVector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator +(UVector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3 operator -(Vector3 a, UVector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    public static Vector3 operator -(UVector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    public static bool operator ==(Vector3 lhs, UVector3 rhs) => lhs == (Vector3)rhs;
    public static bool operator !=(Vector3 lhs, UVector3 rhs) => !(lhs == (Vector3)rhs);
    public static bool operator ==(UVector3 lhs, Vector3 rhs) => (Vector3)lhs == rhs;
    public static bool operator !=(UVector3 lhs, Vector3 rhs) => !((Vector3)lhs == rhs);

    public static implicit operator Vector3(UVector3 v) => new Vector3(v.x, v.y, v.z);
    public static implicit operator UVector3(Vector3 v) { UVector3 r = default; r.x = v.x; r.y = v.y; r.z = v.z; return r; }

    public override bool Equals(object other) => other is Vector3 v && Equals(v);
    public bool Equals(Vector3 other) => x == other.x && y == other.y && z == other.z;
    public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2);
    public override string ToString() => ToString(null, null);
    public string ToString(string format) => ToString(format, null);
    public string ToString(string format, IFormatProvider formatProvider)
    {
        if (string.IsNullOrEmpty(format)) format = "F2";
        formatProvider ??= CultureInfo.InvariantCulture.NumberFormat;
        return string.Format("({0}, {1}, {2})", x.ToString(format, formatProvider), y.ToString(format, formatProvider), z.ToString(format, formatProvider));
    }

    public static Vector3 zero => new Vector3(0F, 0F, 0F);
    public static Vector3 one => new Vector3(1F, 1F, 1F);
    public static Vector3 forward => new Vector3(0F, 0F, 1F);
    public static Vector3 back => new Vector3(0F, 0F, -1F);
    public static Vector3 up => new Vector3(0F, 1F, 0F);
    public static Vector3 down => new Vector3(0F, -1F, 0F);
    public static Vector3 left => new Vector3(-1F, 0F, 0F);
    public static Vector3 right => new Vector3(1F, 0F, 0F);
    public static Vector3 positiveInfinity => new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
    public static Vector3 negativeInfinity => new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
}

[StructLayout(LayoutKind.Sequential)]
public struct Vector4 : IEquatable<Vector4>, IFormattable
{
    public const float kEpsilon = 0.00001F;

    public float x;
    public float y;
    public float z;
    public float w;

    public Vector4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    public Vector4(float x, float y, float z) { this.x = x; this.y = y; this.z = z; w = 0F; }
    public Vector4(float x, float y) { this.x = x; this.y = y; z = 0F; w = 0F; }

    public float this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return x;
                case 1: return y;
                case 2: return z;
                case 3: return w;
                default: throw new IndexOutOfRangeException("Invalid Vector4 index!");
            }
        }
        set
        {
            switch (index)
            {
                case 0: x = value; break;
                case 1: y = value; break;
                case 2: z = value; break;
                case 3: w = value; break;
                default: throw new IndexOutOfRangeException("Invalid Vector4 index!");
            }
        }
    }

    public void Set(float newX, float newY, float newZ, float newW) { x = newX; y = newY; z = newZ; w = newW; }

    public static Vector4 Lerp(Vector4 a, Vector4 b, float t)
    {
        t = Mathf.Clamp01(t);
        return new Vector4(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
    }
    public static Vector4 Scale(Vector4 a, Vector4 b) => new Vector4(a.x * b.x, a.y * b.y, a.z * b.z, a.w * b.w);
    public static float Dot(Vector4 a, Vector4 b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
    public float magnitude => (float)Math.Sqrt(Dot(this, this));
    public float sqrMagnitude => Dot(this, this);
    public static Vector4 Normalize(Vector4 a)
    {
        float mag = a.magnitude;
        if (mag > kEpsilon) return a / mag;
        return zero;
    }
    public Vector4 normalized => Normalize(this);
    public static Vector4 Min(Vector4 lhs, Vector4 rhs) => new Vector4(Mathf.Min(lhs.x, rhs.x), Mathf.Min(lhs.y, rhs.y), Mathf.Min(lhs.z, rhs.z), Mathf.Min(lhs.w, rhs.w));
    public static Vector4 Max(Vector4 lhs, Vector4 rhs) => new Vector4(Mathf.Max(lhs.x, rhs.x), Mathf.Max(lhs.y, rhs.y), Mathf.Max(lhs.z, rhs.z), Mathf.Max(lhs.w, rhs.w));

    public static Vector4 operator +(Vector4 a, Vector4 b) => new Vector4(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);
    public static Vector4 operator -(Vector4 a, Vector4 b) => new Vector4(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);
    public static Vector4 operator -(Vector4 a) => new Vector4(-a.x, -a.y, -a.z, -a.w);
    public static Vector4 operator *(Vector4 a, float d) => new Vector4(a.x * d, a.y * d, a.z * d, a.w * d);
    public static Vector4 operator *(float d, Vector4 a) => new Vector4(a.x * d, a.y * d, a.z * d, a.w * d);
    public static Vector4 operator /(Vector4 a, float d) => new Vector4(a.x / d, a.y / d, a.z / d, a.w / d);
    public static bool operator ==(Vector4 lhs, Vector4 rhs)
    {
        float diffx = lhs.x - rhs.x, diffy = lhs.y - rhs.y, diffz = lhs.z - rhs.z, diffw = lhs.w - rhs.w;
        float sqrmag = diffx * diffx + diffy * diffy + diffz * diffz + diffw * diffw;
        return sqrmag < kEpsilon * kEpsilon;
    }
    public static bool operator !=(Vector4 lhs, Vector4 rhs) => !(lhs == rhs);

    public static implicit operator Vector4(UVector4 v) => new Vector4(v.x, v.y, v.z, v.w);
    public static implicit operator UVector4(Vector4 v) { UVector4 r = default; r.x = v.x; r.y = v.y; r.z = v.z; r.w = v.w; return r; }
    public static implicit operator Vector4(Vector3 v) => new Vector4(v.x, v.y, v.z, 0.0F);
    public static implicit operator Vector3(Vector4 v) => new Vector3(v.x, v.y, v.z);
    public static implicit operator Vector4(Vector2 v) => new Vector4(v.x, v.y, 0.0F, 0.0F);
    public static implicit operator Vector2(Vector4 v) => new Vector2(v.x, v.y);
    public static implicit operator UVector3(Vector4 v) { UVector3 r = default; r.x = v.x; r.y = v.y; r.z = v.z; return r; }
    public static bool operator ==(Vector4 lhs, UVector4 rhs) => lhs == (Vector4)rhs;
    public static bool operator !=(Vector4 lhs, UVector4 rhs) => !(lhs == (Vector4)rhs);
    public static bool operator ==(UVector4 lhs, Vector4 rhs) => (Vector4)lhs == rhs;
    public static bool operator !=(UVector4 lhs, Vector4 rhs) => !((Vector4)lhs == rhs);
    public static implicit operator UnityEngine.Color(Vector4 v) => new UnityEngine.Color(v.x, v.y, v.z, v.w);
    public static implicit operator Vector4(UnityEngine.Color c) => new Vector4(c.r, c.g, c.b, c.a);

    public override bool Equals(object other) => other is Vector4 v && Equals(v);
    public bool Equals(Vector4 other) => x == other.x && y == other.y && z == other.z && w == other.w;
    public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2) ^ (w.GetHashCode() >> 1);
    public override string ToString() => ToString(null, null);
    public string ToString(string format) => ToString(format, null);
    public string ToString(string format, IFormatProvider formatProvider)
    {
        if (string.IsNullOrEmpty(format)) format = "F2";
        formatProvider ??= CultureInfo.InvariantCulture.NumberFormat;
        return string.Format("({0}, {1}, {2}, {3})", x.ToString(format, formatProvider), y.ToString(format, formatProvider),
            z.ToString(format, formatProvider), w.ToString(format, formatProvider));
    }

    public static Vector4 zero => new Vector4(0F, 0F, 0F, 0F);
    public static Vector4 one => new Vector4(1F, 1F, 1F, 1F);
}

[StructLayout(LayoutKind.Sequential)]
public struct Matrix4x4 : IEquatable<Matrix4x4>, IFormattable
{
    // Same field order as UnityEngine.Matrix4x4 (column major)
    public float m00, m10, m20, m30;
    public float m01, m11, m21, m31;
    public float m02, m12, m22, m32;
    public float m03, m13, m23, m33;

    public Matrix4x4(Vector4 column0, Vector4 column1, Vector4 column2, Vector4 column3)
    {
        m00 = column0.x; m01 = column1.x; m02 = column2.x; m03 = column3.x;
        m10 = column0.y; m11 = column1.y; m12 = column2.y; m13 = column3.y;
        m20 = column0.z; m21 = column1.z; m22 = column2.z; m23 = column3.z;
        m30 = column0.w; m31 = column1.w; m32 = column2.w; m33 = column3.w;
    }

    public float this[int row, int column]
    {
        get => this[row + column * 4];
        set => this[row + column * 4] = value;
    }

    public float this[int index]
    {
        get
        {
            switch (index)
            {
                case 0: return m00; case 1: return m10; case 2: return m20; case 3: return m30;
                case 4: return m01; case 5: return m11; case 6: return m21; case 7: return m31;
                case 8: return m02; case 9: return m12; case 10: return m22; case 11: return m32;
                case 12: return m03; case 13: return m13; case 14: return m23; case 15: return m33;
                default: throw new IndexOutOfRangeException("Invalid matrix index!");
            }
        }
        set
        {
            switch (index)
            {
                case 0: m00 = value; break; case 1: m10 = value; break; case 2: m20 = value; break; case 3: m30 = value; break;
                case 4: m01 = value; break; case 5: m11 = value; break; case 6: m21 = value; break; case 7: m31 = value; break;
                case 8: m02 = value; break; case 9: m12 = value; break; case 10: m22 = value; break; case 11: m32 = value; break;
                case 12: m03 = value; break; case 13: m13 = value; break; case 14: m23 = value; break; case 15: m33 = value; break;
                default: throw new IndexOutOfRangeException("Invalid matrix index!");
            }
        }
    }

    public Vector4 GetColumn(int index)
    {
        switch (index)
        {
            case 0: return new Vector4(m00, m10, m20, m30);
            case 1: return new Vector4(m01, m11, m21, m31);
            case 2: return new Vector4(m02, m12, m22, m32);
            case 3: return new Vector4(m03, m13, m23, m33);
            default: throw new IndexOutOfRangeException("Invalid column index!");
        }
    }
    public Vector4 GetRow(int index)
    {
        switch (index)
        {
            case 0: return new Vector4(m00, m01, m02, m03);
            case 1: return new Vector4(m10, m11, m12, m13);
            case 2: return new Vector4(m20, m21, m22, m23);
            case 3: return new Vector4(m30, m31, m32, m33);
            default: throw new IndexOutOfRangeException("Invalid row index!");
        }
    }
    public Vector3 GetPosition() => new Vector3(m03, m13, m23);
    public void SetColumn(int index, Vector4 column)
    {
        this[0, index] = column.x; this[1, index] = column.y; this[2, index] = column.z; this[3, index] = column.w;
    }
    public void SetRow(int index, Vector4 row)
    {
        this[index, 0] = row.x; this[index, 1] = row.y; this[index, 2] = row.z; this[index, 3] = row.w;
    }

    public Vector3 MultiplyPoint(Vector3 point)
    {
        Vector3 res;
        float w;
        res.x = m00 * point.x + m01 * point.y + m02 * point.z + m03;
        res.y = m10 * point.x + m11 * point.y + m12 * point.z + m13;
        res.z = m20 * point.x + m21 * point.y + m22 * point.z + m23;
        w = m30 * point.x + m31 * point.y + m32 * point.z + m33;
        w = 1F / w;
        res.x *= w; res.y *= w; res.z *= w;
        return res;
    }
    public Vector3 MultiplyPoint3x4(Vector3 point)
    {
        Vector3 res;
        res.x = m00 * point.x + m01 * point.y + m02 * point.z + m03;
        res.y = m10 * point.x + m11 * point.y + m12 * point.z + m13;
        res.z = m20 * point.x + m21 * point.y + m22 * point.z + m23;
        return res;
    }
    public Vector3 MultiplyVector(Vector3 vector)
    {
        Vector3 res;
        res.x = m00 * vector.x + m01 * vector.y + m02 * vector.z;
        res.y = m10 * vector.x + m11 * vector.y + m12 * vector.z;
        res.z = m20 * vector.x + m21 * vector.y + m22 * vector.z;
        return res;
    }

    public static Matrix4x4 operator *(Matrix4x4 lhs, Matrix4x4 rhs)
    {
        Matrix4x4 res;
        res.m00 = lhs.m00 * rhs.m00 + lhs.m01 * rhs.m10 + lhs.m02 * rhs.m20 + lhs.m03 * rhs.m30;
        res.m01 = lhs.m00 * rhs.m01 + lhs.m01 * rhs.m11 + lhs.m02 * rhs.m21 + lhs.m03 * rhs.m31;
        res.m02 = lhs.m00 * rhs.m02 + lhs.m01 * rhs.m12 + lhs.m02 * rhs.m22 + lhs.m03 * rhs.m32;
        res.m03 = lhs.m00 * rhs.m03 + lhs.m01 * rhs.m13 + lhs.m02 * rhs.m23 + lhs.m03 * rhs.m33;

        res.m10 = lhs.m10 * rhs.m00 + lhs.m11 * rhs.m10 + lhs.m12 * rhs.m20 + lhs.m13 * rhs.m30;
        res.m11 = lhs.m10 * rhs.m01 + lhs.m11 * rhs.m11 + lhs.m12 * rhs.m21 + lhs.m13 * rhs.m31;
        res.m12 = lhs.m10 * rhs.m02 + lhs.m11 * rhs.m12 + lhs.m12 * rhs.m22 + lhs.m13 * rhs.m32;
        res.m13 = lhs.m10 * rhs.m03 + lhs.m11 * rhs.m13 + lhs.m12 * rhs.m23 + lhs.m13 * rhs.m33;

        res.m20 = lhs.m20 * rhs.m00 + lhs.m21 * rhs.m10 + lhs.m22 * rhs.m20 + lhs.m23 * rhs.m30;
        res.m21 = lhs.m20 * rhs.m01 + lhs.m21 * rhs.m11 + lhs.m22 * rhs.m21 + lhs.m23 * rhs.m31;
        res.m22 = lhs.m20 * rhs.m02 + lhs.m21 * rhs.m12 + lhs.m22 * rhs.m22 + lhs.m23 * rhs.m32;
        res.m23 = lhs.m20 * rhs.m03 + lhs.m21 * rhs.m13 + lhs.m22 * rhs.m23 + lhs.m23 * rhs.m33;

        res.m30 = lhs.m30 * rhs.m00 + lhs.m31 * rhs.m10 + lhs.m32 * rhs.m20 + lhs.m33 * rhs.m30;
        res.m31 = lhs.m30 * rhs.m01 + lhs.m31 * rhs.m11 + lhs.m32 * rhs.m21 + lhs.m33 * rhs.m31;
        res.m32 = lhs.m30 * rhs.m02 + lhs.m31 * rhs.m12 + lhs.m32 * rhs.m22 + lhs.m33 * rhs.m32;
        res.m33 = lhs.m30 * rhs.m03 + lhs.m31 * rhs.m13 + lhs.m32 * rhs.m23 + lhs.m33 * rhs.m33;
        return res;
    }
    // mixed with UnityEngine.Matrix4x4 (e.g. transform.localToWorldMatrix * ourMatrix)
    public static Matrix4x4 operator *(UMatrix4x4 lhs, Matrix4x4 rhs) => (Matrix4x4)lhs * rhs;
    public static Matrix4x4 operator *(Matrix4x4 lhs, UMatrix4x4 rhs) => lhs * (Matrix4x4)rhs;

    public static Vector4 operator *(Matrix4x4 lhs, Vector4 vector)
    {
        Vector4 res;
        res.x = lhs.m00 * vector.x + lhs.m01 * vector.y + lhs.m02 * vector.z + lhs.m03 * vector.w;
        res.y = lhs.m10 * vector.x + lhs.m11 * vector.y + lhs.m12 * vector.z + lhs.m13 * vector.w;
        res.z = lhs.m20 * vector.x + lhs.m21 * vector.y + lhs.m22 * vector.z + lhs.m23 * vector.w;
        res.w = lhs.m30 * vector.x + lhs.m31 * vector.y + lhs.m32 * vector.z + lhs.m33 * vector.w;
        return res;
    }

    public static bool operator ==(Matrix4x4 lhs, Matrix4x4 rhs) =>
        lhs.GetColumn(0) == rhs.GetColumn(0) && lhs.GetColumn(1) == rhs.GetColumn(1) &&
        lhs.GetColumn(2) == rhs.GetColumn(2) && lhs.GetColumn(3) == rhs.GetColumn(3);
    public static bool operator !=(Matrix4x4 lhs, Matrix4x4 rhs) => !(lhs == rhs);

    public Matrix4x4 transpose
    {
        get
        {
            Matrix4x4 r;
            r.m00 = m00; r.m01 = m10; r.m02 = m20; r.m03 = m30;
            r.m10 = m01; r.m11 = m11; r.m12 = m21; r.m13 = m31;
            r.m20 = m02; r.m21 = m12; r.m22 = m22; r.m23 = m32;
            r.m30 = m03; r.m31 = m13; r.m32 = m23; r.m33 = m33;
            return r;
        }
    }
    public static Matrix4x4 Transpose(Matrix4x4 m) => m.transpose;

    public float determinant
    {
        get
        {
            float s0 = m00 * m11 - m10 * m01;
            float s1 = m00 * m12 - m10 * m02;
            float s2 = m00 * m13 - m10 * m03;
            float s3 = m01 * m12 - m11 * m02;
            float s4 = m01 * m13 - m11 * m03;
            float s5 = m02 * m13 - m12 * m03;
            float c5 = m22 * m33 - m32 * m23;
            float c4 = m21 * m33 - m31 * m23;
            float c3 = m21 * m32 - m31 * m22;
            float c2 = m20 * m33 - m30 * m23;
            float c1 = m20 * m32 - m30 * m22;
            float c0 = m20 * m31 - m30 * m21;
            return s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
        }
    }
    public static float Determinant(Matrix4x4 m) => m.determinant;

    public Matrix4x4 inverse
    {
        get
        {
            // cofactor expansion (row/column naming: a{row}{col})
            float a00 = m00, a01 = m01, a02 = m02, a03 = m03;
            float a10 = m10, a11 = m11, a12 = m12, a13 = m13;
            float a20 = m20, a21 = m21, a22 = m22, a23 = m23;
            float a30 = m30, a31 = m31, a32 = m32, a33 = m33;

            float s0 = a00 * a11 - a10 * a01;
            float s1 = a00 * a12 - a10 * a02;
            float s2 = a00 * a13 - a10 * a03;
            float s3 = a01 * a12 - a11 * a02;
            float s4 = a01 * a13 - a11 * a03;
            float s5 = a02 * a13 - a12 * a03;
            float c5 = a22 * a33 - a32 * a23;
            float c4 = a21 * a33 - a31 * a23;
            float c3 = a21 * a32 - a31 * a22;
            float c2 = a20 * a33 - a30 * a23;
            float c1 = a20 * a32 - a30 * a22;
            float c0 = a20 * a31 - a30 * a21;

            float det = s0 * c5 - s1 * c4 + s2 * c3 + s3 * c2 - s4 * c1 + s5 * c0;
            if (det == 0f) return zero;
            float invdet = 1f / det;

            Matrix4x4 r;
            r.m00 = (a11 * c5 - a12 * c4 + a13 * c3) * invdet;
            r.m01 = (-a01 * c5 + a02 * c4 - a03 * c3) * invdet;
            r.m02 = (a31 * s5 - a32 * s4 + a33 * s3) * invdet;
            r.m03 = (-a21 * s5 + a22 * s4 - a23 * s3) * invdet;

            r.m10 = (-a10 * c5 + a12 * c2 - a13 * c1) * invdet;
            r.m11 = (a00 * c5 - a02 * c2 + a03 * c1) * invdet;
            r.m12 = (-a30 * s5 + a32 * s2 - a33 * s1) * invdet;
            r.m13 = (a20 * s5 - a22 * s2 + a23 * s1) * invdet;

            r.m20 = (a10 * c4 - a11 * c2 + a13 * c0) * invdet;
            r.m21 = (-a00 * c4 + a01 * c2 - a03 * c0) * invdet;
            r.m22 = (a30 * s4 - a31 * s2 + a33 * s0) * invdet;
            r.m23 = (-a20 * s4 + a21 * s2 - a23 * s0) * invdet;

            r.m30 = (-a10 * c3 + a11 * c1 - a12 * c0) * invdet;
            r.m31 = (a00 * c3 - a01 * c1 + a02 * c0) * invdet;
            r.m32 = (-a30 * s3 + a31 * s1 - a32 * s0) * invdet;
            r.m33 = (a20 * s3 - a21 * s1 + a22 * s0) * invdet;
            return r;
        }
    }
    public static Matrix4x4 Inverse(Matrix4x4 m) => m.inverse;

    public bool isIdentity => this == identity;
    public UnityEngine.Quaternion rotation => ((UMatrix4x4)this).rotation;
    public Vector3 lossyScale => ((UMatrix4x4)this).lossyScale;
    public bool ValidTRS() => ((UMatrix4x4)this).ValidTRS();

    public static Matrix4x4 TRS(Vector3 pos, UnityEngine.Quaternion q, Vector3 s) => UMatrix4x4.TRS(pos, q, s);
    public static Matrix4x4 Rotate(UnityEngine.Quaternion q) => UMatrix4x4.Rotate(q);
    public static Matrix4x4 Scale(Vector3 vector)
    {
        Matrix4x4 m = default;
        m.m00 = vector.x; m.m11 = vector.y; m.m22 = vector.z; m.m33 = 1F;
        return m;
    }
    public static Matrix4x4 Translate(Vector3 vector)
    {
        Matrix4x4 m = identity;
        m.m03 = vector.x; m.m13 = vector.y; m.m23 = vector.z;
        return m;
    }

    public static Matrix4x4 zero => default;
    public static Matrix4x4 identity
    {
        get
        {
            Matrix4x4 m = default;
            m.m00 = 1F; m.m11 = 1F; m.m22 = 1F; m.m33 = 1F;
            return m;
        }
    }

    public static implicit operator Matrix4x4(UMatrix4x4 u)
    {
        Matrix4x4 m;
        m.m00 = u.m00; m.m10 = u.m10; m.m20 = u.m20; m.m30 = u.m30;
        m.m01 = u.m01; m.m11 = u.m11; m.m21 = u.m21; m.m31 = u.m31;
        m.m02 = u.m02; m.m12 = u.m12; m.m22 = u.m22; m.m32 = u.m32;
        m.m03 = u.m03; m.m13 = u.m13; m.m23 = u.m23; m.m33 = u.m33;
        return m;
    }
    public static implicit operator UMatrix4x4(Matrix4x4 m)
    {
        UMatrix4x4 u = default;
        u.m00 = m.m00; u.m10 = m.m10; u.m20 = m.m20; u.m30 = m.m30;
        u.m01 = m.m01; u.m11 = m.m11; u.m21 = m.m21; u.m31 = m.m31;
        u.m02 = m.m02; u.m12 = m.m12; u.m22 = m.m22; u.m32 = m.m32;
        u.m03 = m.m03; u.m13 = m.m13; u.m23 = m.m23; u.m33 = m.m33;
        return u;
    }

    public override bool Equals(object other) => other is Matrix4x4 m && Equals(m);
    public bool Equals(Matrix4x4 other) =>
        GetColumn(0).Equals(other.GetColumn(0)) && GetColumn(1).Equals(other.GetColumn(1)) &&
        GetColumn(2).Equals(other.GetColumn(2)) && GetColumn(3).Equals(other.GetColumn(3));
    public override int GetHashCode() =>
        GetColumn(0).GetHashCode() ^ (GetColumn(1).GetHashCode() << 2) ^ (GetColumn(2).GetHashCode() >> 2) ^ (GetColumn(3).GetHashCode() >> 1);
    public override string ToString() => ToString(null, null);
    public string ToString(string format) => ToString(format, null);
    public string ToString(string format, IFormatProvider formatProvider)
    {
        if (string.IsNullOrEmpty(format)) format = "F5";
        formatProvider ??= CultureInfo.InvariantCulture.NumberFormat;
        return string.Format("{0}\t{1}\t{2}\t{3}\n{4}\t{5}\t{6}\t{7}\n{8}\t{9}\t{10}\t{11}\n{12}\t{13}\t{14}\t{15}\n",
            m00.ToString(format, formatProvider), m01.ToString(format, formatProvider), m02.ToString(format, formatProvider), m03.ToString(format, formatProvider),
            m10.ToString(format, formatProvider), m11.ToString(format, formatProvider), m12.ToString(format, formatProvider), m13.ToString(format, formatProvider),
            m20.ToString(format, formatProvider), m21.ToString(format, formatProvider), m22.ToString(format, formatProvider), m23.ToString(format, formatProvider),
            m30.ToString(format, formatProvider), m31.ToString(format, formatProvider), m32.ToString(format, formatProvider), m33.ToString(format, formatProvider));
    }
}

/// <summary>RectTransformUtility with the managed Vector2 (Unity's takes out UnityEngine.Vector2).</summary>
public static class RectTransformUtility
{
    public static bool RectangleContainsScreenPoint(UnityEngine.RectTransform rect, Vector2 screenPoint) =>
        UnityEngine.RectTransformUtility.RectangleContainsScreenPoint(rect, screenPoint);
    public static bool RectangleContainsScreenPoint(UnityEngine.RectTransform rect, Vector2 screenPoint, UnityEngine.Camera cam) =>
        UnityEngine.RectTransformUtility.RectangleContainsScreenPoint(rect, screenPoint, cam);
    public static bool ScreenPointToLocalPointInRectangle(UnityEngine.RectTransform rect, Vector2 screenPoint, UnityEngine.Camera cam, out Vector2 localPoint)
    {
        bool ok = UnityEngine.RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, screenPoint, cam, out UVector2 lp);
        localPoint = lp;
        return ok;
    }
    public static bool ScreenPointToWorldPointInRectangle(UnityEngine.RectTransform rect, Vector2 screenPoint, UnityEngine.Camera cam, out Vector3 worldPoint)
    {
        bool ok = UnityEngine.RectTransformUtility.ScreenPointToWorldPointInRectangle(rect, screenPoint, cam, out UVector3 wp);
        worldPoint = wp;
        return ok;
    }
    public static Vector2 WorldToScreenPoint(UnityEngine.Camera cam, Vector3 worldPoint) =>
        UnityEngine.RectTransformUtility.WorldToScreenPoint(cam, worldPoint);
}
