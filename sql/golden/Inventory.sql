SET NOCOUNT ON;
IF DB_NAME()<>N'AmsPoloxi_Golden' THROW 53003,'Golden database only.',1;
SELECT s.name AS [Schema],t.name AS [Table],p.n AS GoldenRows,src.n AS OriginalRows,
 CASE WHEN p.n=0 THEN 'Empty' WHEN s.name IN ('Master','IAM','Core','Agency') OR t.name LIKE '%Option' THEN 'Review configuration' ELSE 'Review fixture' END Disposition
FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
CROSS APPLY(SELECT SUM(rows) n FROM sys.partitions WHERE object_id=t.object_id AND index_id IN(0,1)) p
OUTER APPLY(SELECT SUM(part.rows) n FROM AmsPoloxi.sys.tables st JOIN AmsPoloxi.sys.schemas ss ON ss.schema_id=st.schema_id JOIN AmsPoloxi.sys.partitions part ON part.object_id=st.object_id AND part.index_id IN(0,1) WHERE ss.name=s.name AND st.name=t.name) src
ORDER BY s.name,t.name;
