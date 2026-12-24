using System;
using System.Collections.Generic;
using System.Linq;

namespace ValidationStage.Devices
{
    // Pivot 찾기 / Scan 계산식. 18.CSH030EX_4Line_Calibration (F_Vision.cs, FAutoLearn/FZCoefficient.cs) 의 식을 그대로 옮겼다.
    // 하드웨어와 분리해 두어 같은 입력으로 참고 프로젝트 결과와 비교할 수 있다.
    internal static class MeasureMath
    {
        public const double MinToRad = Math.PI / (180 * 60);
        public const double RadToMin = 180 * 60 / Math.PI;

        // 프로브 배치 (참고 프로젝트 F_Vision.MotorizedFindMarks 와 같음, µm)
        private const double ProbeTZDistance = 45000;    // TZ1 - TZ2
        private const double ProbeTXDistance = 83000;    // TX - (TY1 + TY2) / 2
        private const double ProbeTYDistance = 120000;   // TY1 - TY2
        private const double GlassLength = 1510;         // ProbeZcompensationForTXTY 의 1510

        // 2차원 회전 중심: 점 x0 를 중심 c 로 angle 만큼 돌리면 x1 이 될 때의 c.
        // (R - I) c = R x0 - x1  (F_Vision.FindPivot 의 RotationZ2x2 / MatrixCross / InverseU 와 같은 계산)
        public static double[] RotationCenter2D(double angleMin, double[] x0, double[] x1)
        {
            double a = angleMin * MinToRad;
            double c = Math.Cos(a), s = Math.Sin(a);
            double rx0 = c * x0[0] - s * x0[1] - x1[0];
            double rx1 = s * x0[0] + c * x0[1] - x1[1];
            // M = R - I = [[c-1, -s], [s, c-1]]
            double m00 = c - 1, m01 = -s, m10 = s, m11 = c - 1;
            double det = m00 * m11 - m01 * m10;
            return new[]
            {
                (m11 * rx0 - m01 * rx1) / det,
                (-m10 * rx0 + m00 * rx1) / det
            };
        }

        // 점 5개 이상으로 3차원 원을 맞춘다 (FZCoefficient.PseudoCircle: SVD 로 평면 법선 → 평면 투영 → x² + y² + Ax + By + C = 0 최소제곱).
        // 반환: 원 중심 X, Y, Z 와 반경 (입력과 같은 단위). normal 에 평면 법선 (부호는 정해지지 않음 - 중심에는 영향 없음).
        public static double[] PseudoCircle(double[,] points, out double[] normal)
        {
            int n = points.GetLength(0);
            var p = new double[n][];
            var centroid = new double[3];
            for (int i = 0; i < n; i++)
            {
                p[i] = new[] { points[i, 0], points[i, 1], points[i, 2] };
                for (int k = 0; k < 3; k++)
                {
                    centroid[k] += p[i][k] / n;
                }
            }

            // 중심화한 점들의 공분산의 최소 고유값 고유벡터 = SVD 의 최소 특이값 방향 (평면 법선)
            var cov = new double[3, 3];
            foreach (double[] pt in p)
            {
                for (int r = 0; r < 3; r++)
                {
                    for (int col = 0; col < 3; col++)
                    {
                        cov[r, col] += (pt[r] - centroid[r]) * (pt[col] - centroid[col]);
                    }
                }
            }
            double[] n0 = SmallestEigenVector(cov);
            normal = n0;

            // 평면 투영
            var projected = p.Select(pt =>
            {
                double dist = Dot(Sub(pt, centroid), n0);
                return Sub(pt, Scale(n0, dist));
            }).ToArray();
            var centerOnPlane = new double[3];
            foreach (double[] pt in projected)
            {
                for (int k = 0; k < 3; k++)
                {
                    centerOnPlane[k] += pt[k] / n;
                }
            }

            // 가장 먼 두 점으로 평면 X 축
            int i1 = 0, i2 = 1;
            double maxDist = 0;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    double d = Norm(Sub(projected[i], projected[j]));
                    if (d > maxDist)
                    {
                        maxDist = d; i1 = i; i2 = j;
                    }
                }
            }
            double[] eX = Normalize(Sub(projected[i2], projected[i1]));
            double[] eY = Normalize(Cross(n0, eX));

            // x² + y² + A x + B y + C = 0 최소제곱 (정규방정식)
            var ata = new double[3, 3];
            var atb = new double[3];
            foreach (double[] pt in projected)
            {
                double[] d = Sub(pt, centerOnPlane);
                double x = Dot(d, eX), y = Dot(d, eY);
                double[] row = { x, y, 1 };
                double b = -(x * x + y * y);
                for (int r = 0; r < 3; r++)
                {
                    atb[r] += row[r] * b;
                    for (int col = 0; col < 3; col++)
                    {
                        ata[r, col] += row[r] * row[col];
                    }
                }
            }
            double[] sol = Solve3(ata, atb);
            double xc = -sol[0] / 2;
            double yc = -sol[1] / 2;
            double radius = Math.Sqrt(xc * xc + yc * yc - sol[2]);
            double[] center = Add(Add(centerOnPlane, Scale(eX, xc)), Scale(eY, yc));
            return new[] { center[0], center[1], center[2], radius };
        }

        // 두 직선 (점 p + t·d) 의 가장 가까운 점과 거리 (F_Vision.SavePivots 의 Line3D.ClosestPointsBetweenLines).
        public static void ClosestPointsBetweenLines(double[] p0, double[] d0, double[] p1, double[] d1,
            out double distance, out double[] onFirst, out double[] onSecond)
        {
            double[] w = Sub(p0, p1);
            double a = Dot(d0, d0), b = Dot(d0, d1), c = Dot(d1, d1), d = Dot(d0, w), e = Dot(d1, w);
            double denom = a * c - b * b;
            double s, t;
            if (Math.Abs(denom) < 1e-12)
            {
                s = 0;
                t = e / c;   // 평행: 첫 직선의 p0 에서 내린 수선
            }
            else
            {
                s = (b * e - c * d) / denom;
                t = (a * e - b * d) / denom;
            }
            onFirst = Add(p0, Scale(d0, s));
            onSecond = Add(p1, Scale(d1, t));
            distance = Norm(Sub(onFirst, onSecond));
        }

        // 7개 프로브 값 (참고 프로젝트 부호 = ProbeTiltCorrection.Signs 를 곱한 값, µm) → pTX, pTY, pTZ (arcmin), pTX/pTY (rad)
        // F_Vision.MotorizedFindMarks 의 gageData 계산과 같다.
        public static void ProbeAngles(double[] g, out double txRad, out double tyRad, out double tzMin)
        {
            txRad = Math.Atan((g[4] - (g[5] + g[6]) / 2) / ProbeTXDistance);
            tyRad = Math.Atan((g[5] - g[6]) / ProbeTYDistance);
            tzMin = -Math.Atan((g[2] - g[3]) / ProbeTZDistance) * RadToMin;
        }

        // F_Vision.ProbeZcompensationForTXTY: Fid Org 가 없으면 pz 그대로.
        // csOrgProbe = CSHorg 에서의 프로브 X, Y (µm), fidOrg = Fid Org X, Y (µm)
        public static double ProbeZCompensation(double px, double py, double pz, double txRad, double tyRad,
            double[] csOrgProbe, double[] fidOrg)
        {
            if (fidOrg == null || csOrgProbe == null)
            {
                return pz;
            }
            double curX = -(px - csOrgProbe[0]) + fidOrg[0];
            double curY = py - csOrgProbe[1] + fidOrg[1];
            double pT = Math.Sqrt(txRad * txRad + tyRad * tyRad);
            double res = 0;
            res -= Math.Tan(tyRad) * curX;
            res -= Math.Tan(txRad) * curY;
            res += GlassLength * (1 / Math.Cos(pT) - 1);
            return res + pz;
        }

        // F_Vision.CalcPrismTYCorrection (각분 입력, 각분 반환). 참고 프로젝트처럼 프로브 쪽은 orgTY, orgTZ 에 프로브 TX 를 두 번 넘긴다
        // (2026-12-23 확인: P45/PTX 회전에서는 비전 쪽 보정과 같은 값이 나온다).
        public static double PrismTYCorrection(double angleMin, double orgTY, double orgTZ)
        {
            if (orgTY == 0.0 && orgTZ == 0.0)
            {
                return 0.0;
            }
            double cosAngle = Math.Cos(angleMin * MinToRad);
            double sinTY = orgTZ * orgTY * (1.0 - cosAngle) / (orgTZ * orgTZ + orgTY * orgTY * cosAngle);
            return Math.Asin(sinTY) / MinToRad;
        }

        // 프로브 각도 (arcmin) → 프리즘 좌표계 (F_Vision.SaveMeasuredData 의 프리즘 분기: ConvertTXTYTZofCSHtoPrism(bProbe) + PTY 보정)
        // 반환: prism TX, TY, TZ (arcmin)
        public static double[] ProbePrism(double pTX, double pTY, double pTZ)
        {
            double prismTX = (pTY + pTZ) / 1.414213562;
            double prismTZ = (-pTY + pTZ) / 1.414213562;
            double compT45 = PrismTYCorrection(prismTZ, pTX, pTX);
            double compPTX = PrismTYCorrection(prismTX, pTX, pTX);
            return new[] { prismTX, pTX + compT45 - compPTX, prismTZ };
        }

        // 비전 TX, TY, TZ 영점 (arcmin) 이 프리즘 값에 주는 몫 (ConvertTXTYTZofCSHtoPrism 의 선형 부분): prism TX, TY, TZ
        public static double[] PrismOfOffset(double tx, double ty, double tz)
        {
            return new[] { (ty + tz) / 1.414213562, tx, (-ty + tz) / 1.414213562 };
        }

        #region 벡터 / 행렬

        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        private static double[] Scale(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s };
        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        private static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
        private static double[] Normalize(double[] a) => Scale(a, 1 / Norm(a));
        private static double[] Cross(double[] a, double[] b) => new[]
        {
            a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0]
        };

        // 3x3 대칭 행렬의 가장 작은 고유값의 고유벡터 (Jacobi)
        private static double[] SmallestEigenVector(double[,] m)
        {
            var a = (double[,])m.Clone();
            var v = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 100; sweep++)
            {
                double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
                double diag = Math.Abs(a[0, 0]) + Math.Abs(a[1, 1]) + Math.Abs(a[2, 2]);
                if (off <= 1e-15 * Math.Max(diag, 1e-300))
                {
                    break;
                }
                for (int pIdx = 0; pIdx < 2; pIdx++)
                {
                    for (int q = pIdx + 1; q < 3; q++)
                    {
                        if (a[pIdx, q] == 0)
                        {
                            continue;
                        }
                        double theta = (a[q, q] - a[pIdx, pIdx]) / (2 * a[pIdx, q]);
                        double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        if (theta == 0)
                        {
                            t = 1;
                        }
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int k = 0; k < 3; k++)
                        {
                            double akp = a[k, pIdx], akq = a[k, q];
                            a[k, pIdx] = c * akp - s * akq;
                            a[k, q] = s * akp + c * akq;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double apk = a[pIdx, k], aqk = a[q, k];
                            a[pIdx, k] = c * apk - s * aqk;
                            a[q, k] = s * apk + c * aqk;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double vkp = v[k, pIdx], vkq = v[k, q];
                            v[k, pIdx] = c * vkp - s * vkq;
                            v[k, q] = s * vkp + c * vkq;
                        }
                    }
                }
            }
            int min = 0;
            for (int i = 1; i < 3; i++)
            {
                if (a[i, i] < a[min, min])
                {
                    min = i;
                }
            }
            return Normalize(new[] { v[0, min], v[1, min], v[2, min] });
        }

        // 회전 각도를 아는 3차원 회전 중심 (프리즘 피벗 '각도 사용' 방식, 원 맞춤 PseudoCircle 대신).
        // points[j] = 마크 위치, rotations[j] = points[refIndex] 대비 회전 벡터 (rad, 비전 TX, TY, TZ 변화).
        // p_j − C = R_j (p_ref − C) → (I − R_j) C = p_j − R_j p_ref 를 최소제곱으로 풀고 (RotationCenter2D 와 같은 모델),
        // 축 방향 성분은 정해지지 않으므로 (C − p_ref)·축 = 0 (원 중심 = 기준점에서 축에 내린 수선의 발) 을 함께 푼다.
        // 위치 회전 = 회전 벡터 × sign. 비전 각도는 sign = −1 (VisionRotationSign, FindPivot 의 평면 대응에서 유도).
        // 반환: 중심 X, Y, Z 와 반경 (PseudoCircle 과 같은 형식). residual = 식의 RMS 잔차 (입력 위치 단위).
        public static double[] RotationCenter3D(double[][] points, double[][] rotations, int refIndex, int sign, out double residual)
        {
            double[] axis = Normalize(rotations.OrderByDescending(Norm).First());
            var m = new double[3, 3];
            var b = new double[3];
            // (C − p_ref)·축 = 0
            double ap = Dot(axis, points[refIndex]);
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    m[r, c] += axis[r] * axis[c];
                }
                b[r] += axis[r] * ap;
            }
            var rows = new List<Tuple<double[,], double[]>>();
            for (int j = 0; j < points.Length; j++)
            {
                if (j == refIndex)
                {
                    continue;
                }
                double[,] rot = RotationMatrix(Scale(rotations[j], sign));
                double[] rp = MatVec(rot, points[refIndex]);
                var a = new double[3, 3];
                var y = new double[3];
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        a[r, c] = (r == c ? 1 : 0) - rot[r, c];
                    }
                    y[r] = points[j][r] - rp[r];
                }
                rows.Add(Tuple.Create(a, y));
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        for (int k = 0; k < 3; k++)
                        {
                            m[r, c] += a[k, r] * a[k, c];
                        }
                    }
                    for (int k = 0; k < 3; k++)
                    {
                        b[r] += a[k, r] * y[k];
                    }
                }
            }
            double[] center = Solve3(m, b);
            double sum = 0;
            foreach (var row in rows)
            {
                double[] ac = MatVec(row.Item1, center);
                double[] e = Sub(ac, row.Item2);
                sum += Dot(e, e);
            }
            residual = Math.Sqrt(sum / (3.0 * rows.Count));
            double radius = Norm(Sub(center, points[refIndex]));
            return new[] { center[0], center[1], center[2], radius };
        }

        // 비전 TX, TY, TZ 변화 (회전 벡터로 볼 때) 와 비전 X, Y, Z 위치 회전의 부호 관계.
        // FindPivot 의 평면 대응 TX: (Y, −Z), TY: (−X, −Z), TZ: (−X, Y) 와 RotationCenter2D (평면에서 +각도 = 반시계) 에서:
        // TX +θ → Y 가 −Z 쪽으로 = X 축 오른손 회전 −θ, TY +θ → X 가 Z 쪽으로 = Y 축 −θ, TZ +θ → X 가 −Y 쪽으로 = Z 축 −θ. 세 축 모두 −1.
        public const int VisionRotationSign = -1;

        // 3x3 역행렬 (행렬식 절댓값이 minDet 보다 작으면 null)
        public static double[,] Inverse3(double[,] m, double minDet)
        {
            double det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
                - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
                + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
            if (double.IsNaN(det) || Math.Abs(det) < minDet)
            {
                return null;
            }
            var inv = new double[3, 3];
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    // 여인수 (c, r) / det
                    int r1 = (c + 1) % 3, r2 = (c + 2) % 3, c1 = (r + 1) % 3, c2 = (r + 2) % 3;
                    inv[r, c] = (m[r1, c1] * m[r2, c2] - m[r1, c2] * m[r2, c1]) / det;
                }
            }
            return inv;
        }

        public static double[] MatVec(double[,] m, double[] v)
        {
            return new[]
            {
                m[0, 0] * v[0] + m[0, 1] * v[1] + m[0, 2] * v[2],
                m[1, 0] * v[0] + m[1, 1] * v[1] + m[1, 2] * v[2],
                m[2, 0] * v[0] + m[2, 1] * v[1] + m[2, 2] * v[2]
            };
        }

        // 회전 벡터 (rad) → 회전 행렬 (로드리게스)
        private static double[,] RotationMatrix(double[] w)
        {
            double t = Norm(w);
            var m = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            if (t < 1e-15)
            {
                return m;
            }
            double[] k = Scale(w, 1 / t);
            double c = Math.Cos(t), s = Math.Sin(t), v = 1 - c;
            m[0, 0] = c + k[0] * k[0] * v;        m[0, 1] = k[0] * k[1] * v - k[2] * s; m[0, 2] = k[0] * k[2] * v + k[1] * s;
            m[1, 0] = k[1] * k[0] * v + k[2] * s; m[1, 1] = c + k[1] * k[1] * v;        m[1, 2] = k[1] * k[2] * v - k[0] * s;
            m[2, 0] = k[2] * k[0] * v - k[1] * s; m[2, 1] = k[2] * k[1] * v + k[0] * s; m[2, 2] = c + k[2] * k[2] * v;
            return m;
        }

        // 3x3 연립방정식 (부분 피벗 가우스 소거)
        private static double[] Solve3(double[,] m, double[] b)
        {
            var a = new double[3, 4];
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 3; c++)
                {
                    a[r, c] = m[r, c];
                }
                a[r, 3] = b[r];
            }
            for (int col = 0; col < 3; col++)
            {
                int pivot = col;
                for (int r = col + 1; r < 3; r++)
                {
                    if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col]))
                    {
                        pivot = r;
                    }
                }
                for (int c = 0; c < 4; c++)
                {
                    double tmp = a[col, c]; a[col, c] = a[pivot, c]; a[pivot, c] = tmp;
                }
                for (int r = 0; r < 3; r++)
                {
                    if (r == col)
                    {
                        continue;
                    }
                    double f = a[r, col] / a[col, col];
                    for (int c = col; c < 4; c++)
                    {
                        a[r, c] -= f * a[col, c];
                    }
                }
            }
            return new[] { a[0, 3] / a[0, 0], a[1, 3] / a[1, 1], a[2, 3] / a[2, 2] };
        }

        #endregion
    }
}
