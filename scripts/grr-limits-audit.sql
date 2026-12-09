-- TASK-030 / SPEC-GRR-LIMITS v1.0 LIM-028: đếm Study GR&R có cấu hình ngoài giới hạn hiện hành.
-- CHỈ ĐỌC (chỉ có SELECT). Chạy trên BẢN SAO CSDL trước khi triển khai, không chạy trên tệp đang dùng.
-- Giới hạn (GrrConfigurationLimits): a 2–500, b 2–100, r 2–20, N = a × b × r ≤ 10.000. AR&R không thuộc phạm vi.
-- Ví dụ: node scripts/grr-limits-audit.mjs <bản-sao.db>   (hoặc sqlite3 -readonly <bản-sao.db> < scripts/grr-limits-audit.sql)

-- 1) Tổng hợp theo loại vi phạm, có/không có số đo, có/không có run.
WITH grr AS (
    SELECT s.Id,
           s.IsArchived,
           c.NumberOfParts AS a,
           c.NumberOfAppraisers AS b,
           c.NumberOfTrials AS r,
           CAST(c.NumberOfParts AS INTEGER) * c.NumberOfAppraisers * c.NumberOfTrials AS n,
           (SELECT COUNT(*) FROM GrrObservations o WHERE o.StudyId = s.Id) AS observations,
           (SELECT COUNT(*) FROM GrrAnalysisRuns g WHERE g.StudyId = s.Id) AS runs
    FROM AnalysisStudies s
    JOIN StudyConfigurations c ON c.StudyId = s.Id
    WHERE s.Type = 'Grr'
),
classified AS (
    SELECT *,
           TRIM(
               CASE WHEN a < 2 OR a > 500 THEN 'E-LIM-PARTS ' ELSE '' END ||
               CASE WHEN b < 2 OR b > 100 THEN 'E-LIM-APPRAISERS ' ELSE '' END ||
               CASE WHEN r < 2 OR r > 20 THEN 'E-LIM-TRIALS ' ELSE '' END ||
               CASE WHEN a >= 1 AND b >= 1 AND r >= 1 AND n > 10000 THEN 'E-LIM-TOTAL' ELSE '' END) AS violation
    FROM grr
)
SELECT CASE WHEN violation = '' THEN 'TRONG GIỚI HẠN' ELSE violation END AS loai_vi_pham,
       CASE WHEN n BETWEEN 10001 AND 10029 THEN 'có' ELSE 'không' END AS khoang_10001_10029,
       CASE WHEN observations > 0 THEN 'có số đo' ELSE 'không có số đo' END AS so_do,
       CASE WHEN runs > 0 THEN 'có run' ELSE 'không có run' END AS run_phan_tich,
       CASE WHEN IsArchived THEN 'đã lưu trữ' ELSE 'đang dùng' END AS luu_tru,
       COUNT(*) AS so_study
FROM classified
GROUP BY 1, 2, 3, 4, 5
ORDER BY 1, 2, 3, 4, 5;

-- 2) Danh sách chi tiết Study GR&R ngoài giới hạn.
SELECT s.Id, s.Code, s.Status, s.IsArchived,
       c.NumberOfParts AS a, c.NumberOfAppraisers AS b, c.NumberOfTrials AS r,
       CAST(c.NumberOfParts AS INTEGER) * c.NumberOfAppraisers * c.NumberOfTrials AS n,
       (SELECT COUNT(*) FROM GrrObservations o WHERE o.StudyId = s.Id) AS observations,
       (SELECT COUNT(*) FROM GrrAnalysisRuns g WHERE g.StudyId = s.Id) AS runs
FROM AnalysisStudies s
JOIN StudyConfigurations c ON c.StudyId = s.Id
WHERE s.Type = 'Grr'
  AND (c.NumberOfParts NOT BETWEEN 2 AND 500
       OR c.NumberOfAppraisers NOT BETWEEN 2 AND 100
       OR c.NumberOfTrials NOT BETWEEN 2 AND 20
       OR CAST(c.NumberOfParts AS INTEGER) * c.NumberOfAppraisers * c.NumberOfTrials > 10000)
ORDER BY s.Code;
