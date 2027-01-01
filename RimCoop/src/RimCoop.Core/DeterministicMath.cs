using System;

namespace RimCoop.Core {
/// <summary>
/// Sines, powers and logarithms that give the same bits on every computer. The C library's versions differ
/// between systems in the last bit. These use only +, -, *, / and the square root, which IEEE 754 defines
/// exactly, and the .NET runtime never merges them into fused operations. Accuracy is far above what a float
/// result needs; results of whole-number powers are exact whenever they can be.
/// </summary>
public static class DeterministicMath {
 const double Ln2High = 6.93147180369123816490e-01, Ln2Low = 1.90821492927058770002e-10;
 const double Ln2 = 6.93147180559945309417e-01, Ln10 = 2.30258509299404568402;
 // pi/2 in three parts: k * part is exact for the k used here, so the reduction loses nothing.
 const double HalfPi1 = 1.57079632673412561417e+00, HalfPi2 = 6.07710050630396597660e-11, HalfPi3 = 2.02226624871116645580e-21;
 const double Pi = 3.14159265358979323846, HalfPi = 1.57079632679489661923;

 static bool Negative(double x) => BitConverter.DoubleToInt64Bits(x) < 0;
 static double TwoTo(int e) => BitConverter.Int64BitsToDouble((long)(e + 1023) << 52);

 /// <summary>x = mantissa * 2^exponent with the mantissa in [sqrt(1/2), sqrt(2)); x is positive and finite.</summary>
 static double Split(double x, out int exponent) {
  exponent = 0;
  long bits = BitConverter.DoubleToInt64Bits(x);
  if (bits < (1L << 52)) { x *= TwoTo(54); exponent = -54; bits = BitConverter.DoubleToInt64Bits(x); }
  exponent += (int)(bits >> 52) - 1023;
  double m = BitConverter.Int64BitsToDouble((bits & 0x000FFFFFFFFFFFFFL) | 0x3FF0000000000000L);
  if (m > 1.4142135623730951) { m *= 0.5; exponent++; }
  return m;
 }

 /// <summary>log of a mantissa near 1: 2 * (s + s^3/3 + s^5/5 + ...) with s = (m-1)/(m+1).</summary>
 static double LogNearOne(double m) {
  double s = (m - 1) / (m + 1), z = s * s, sum = 0;
  for (int k = 23; k >= 3; k -= 2) sum = sum * z + 1.0 / k;
  return 2 * s + 2 * s * z * sum;
 }

 public static double Log(double x) {
  if (double.IsNaN(x) || x < 0) return double.NaN;
  if (x == 0) return double.NegativeInfinity;
  if (double.IsPositiveInfinity(x)) return x;
  double m = Split(x, out int e);
  return e * Ln2High + (LogNearOne(m) + e * Ln2Low);
 }

 public static double Log(double a, double newBase) {
  if (double.IsNaN(a) || double.IsNaN(newBase) || newBase == 1 || a != 1 && (newBase == 0 || double.IsPositiveInfinity(newBase))) return double.NaN;
  return Log(a) / Log(newBase);
 }

 public static double Log10(double x) => Log(x) / Ln10;

 public static double Log2(double x) {
  if (!(x > 0) || double.IsPositiveInfinity(x)) return Log(x);
  double m = Split(x, out int e);
  return m == 1 ? e : e + LogNearOne(m) / Ln2;
 }

 public static double Exp(double x) {
  if (double.IsNaN(x)) return x;
  if (x > 709.782712893384) return double.PositiveInfinity;
  if (x < -745.1332191019412) return 0;
  double k = Math.Floor(x / Ln2 + 0.5), r = x - k * Ln2High - k * Ln2Low, sum = 1;
  for (int n = 14; n >= 1; n--) sum = 1 + r * sum / n;
  int e = (int)k;
  if (e > 1023) return sum * TwoTo(1023) * TwoTo(e - 1023);
  if (e < -1022) return sum * TwoTo(e + 54) * TwoTo(-54);
  return sum * TwoTo(e);
 }

 public static double Pow(double x, double y) {
  if (y == 0 || x == 1) return 1;
  if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
  if (double.IsInfinity(y)) {
   double size = Math.Abs(x);
   return size == 1 ? 1 : (size > 1) == (y > 0) ? double.PositiveInfinity : 0;
  }
  bool whole = Math.Floor(y) == y;
  bool odd = whole && Math.Abs(y) < 9007199254740992.0 && ((long)y & 1) != 0;
  if (x == 0 || double.IsInfinity(x)) {
   bool large = double.IsInfinity(x) == (y > 0);
   double result = large ? double.PositiveInfinity : 0;
   return odd && Negative(x) ? -result : result;
  }
  if (whole && Math.Abs(y) <= 64) {
   double power = 1, factor = x;
   for (int n = (int)Math.Abs(y); n > 0; n >>= 1, factor *= factor) if ((n & 1) != 0) power *= factor;
   // A power that left the range of doubles on the way is taken through the logarithm instead.
   if (power != 0 && !double.IsInfinity(power)) return y > 0 ? power : 1 / power;
  }
  if (x < 0) {
   if (!whole) return double.NaN;
   double magnitude = Exp(y * Log(-x));
   return odd ? -magnitude : magnitude;
  }
  return Exp(y * Log(x));
 }

 public static double Sqrt(double x) => Math.Sqrt(x);

 public static double Cbrt(double x) {
  if (x == 0 || double.IsNaN(x) || double.IsInfinity(x)) return x;
  double size = Math.Abs(x), root = Exp(Log(size) / 3);
  root -= (root - size / (root * root)) / 3;   // one Newton step: exact cubes come out exactly
  return x < 0 ? -root : root;
 }

 /// <summary>x as quarter * pi/2 + r with |r| about pi/4 at most.</summary>
 static double Reduce(double x, out int quarter) {
  if (Math.Abs(x) > 1e6) x = Math.IEEERemainder(x, 2 * Pi);   // an exact operation, so still the same everywhere
  double k = Math.Floor(x / HalfPi + 0.5);
  quarter = (int)((long)k & 3);
  return x - k * HalfPi1 - k * HalfPi2 - k * HalfPi3;
 }

 static double SinKernel(double r) {
  double z = r * r, sum = 1;
  for (int n = 19; n >= 3; n -= 2) sum = 1 - z * sum / (n * (n - 1));
  return r * sum;
 }

 static double CosKernel(double r) {
  double z = r * r, sum = 1;
  for (int n = 20; n >= 2; n -= 2) sum = 1 - z * sum / (n * (n - 1));
  return sum;
 }

 public static double Sin(double x) {
  if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
  if (x == 0) return x;
  double r = Reduce(x, out int quarter);
  switch (quarter) { case 0: return SinKernel(r); case 1: return CosKernel(r); case 2: return -SinKernel(r); default: return -CosKernel(r); }
 }

 public static double Cos(double x) {
  if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
  double r = Reduce(x, out int quarter);
  switch (quarter) { case 0: return CosKernel(r); case 1: return -SinKernel(r); case 2: return -CosKernel(r); default: return SinKernel(r); }
 }

 public static double Tan(double x) {
  if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
  if (x == 0) return x;
  double r = Reduce(x, out int quarter);
  return (quarter & 1) == 0 ? SinKernel(r) / CosKernel(r) : -CosKernel(r) / SinKernel(r);
 }

 public static double Atan(double x) {
  if (double.IsNaN(x) || x == 0) return x;
  if (double.IsInfinity(x)) return x > 0 ? HalfPi : -HalfPi;
  double size = Math.Abs(x);
  bool flip = size > 1;
  if (flip) size = 1 / size;
  // Halving the angle twice leaves at most tan(pi/16), where the series converges fast.
  for (int i = 0; i < 2; i++) size = size / (1 + Math.Sqrt(1 + size * size));
  double z = size * size, sum = 0;
  for (int k = 25; k >= 3; k -= 2) sum = sum * z + ((k & 2) != 0 ? -1.0 : 1.0) / k;
  double angle = 4 * (size + size * z * sum);
  if (flip) angle = HalfPi - angle;
  return x < 0 ? -angle : angle;
 }

 public static double Atan2(double y, double x) {
  if (double.IsNaN(x) || double.IsNaN(y)) return double.NaN;
  if (y == 0) return Negative(x) ? (Negative(y) ? -Pi : Pi) : y;
  if (x == 0) return y > 0 ? HalfPi : -HalfPi;
  if (double.IsInfinity(x)) {
   double angle = double.IsInfinity(y) ? (x > 0 ? Pi / 4 : 3 * Pi / 4) : (x > 0 ? 0 : Pi);
   return y < 0 ? -angle : angle;
  }
  if (double.IsInfinity(y)) return y > 0 ? HalfPi : -HalfPi;
  double a = Atan(y / x);
  return x > 0 ? a : y > 0 ? a + Pi : a - Pi;
 }

 public static double Asin(double x) => x < -1 || x > 1 ? double.NaN : Atan2(x, Math.Sqrt((1 - x) * (1 + x)));
 public static double Acos(double x) => x < -1 || x > 1 ? double.NaN : Atan2(Math.Sqrt((1 - x) * (1 + x)), x);
 public static double Sinh(double x) => Math.Abs(x) < 1e-4 ? x + x * x * x / 6 : (Exp(x) - Exp(-x)) / 2;
 public static double Cosh(double x) => (Exp(x) + Exp(-x)) / 2;
 public static double Tanh(double x) => Math.Abs(x) > 22 ? Math.Sign(x) : Sinh(x) / Cosh(x);
}
}
