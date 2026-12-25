-- Apenas em cópia privada. O resultado contém totais financeiros.
-- Não grave em logs de CI, screenshots, repositório ou mensagens.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT "Ano", "Mes", "Paga"::text AS status_original,
       count(*) AS quantidade, count(DISTINCT "Id") AS ids_unicos,
       sum("ValorParcela"::numeric) AS parcelas,
       count(*) FILTER (WHERE "ValorParcela"::numeric <> round("ValorParcela"::numeric, 2)) AS revisar_centavos,
       count(*) FILTER (WHERE extract(month FROM "DataVencimento"::date) <> "Mes"
           OR extract(year FROM "DataVencimento"::date) <> "Ano") AS revisar_competencia
FROM "Contas" GROUP BY "Ano", "Mes", "Paga" ORDER BY 1, 2, 3;
SELECT "Ano", "Mes", count(*) AS quantidade, count(DISTINCT "Id") AS ids_unicos,
       sum("ValorTotal"::numeric) AS agregado_bruto,
       count(*) > 1 AS revisar_duplicidade
FROM "Receitas" GROUP BY "Ano", "Mes" ORDER BY 1, 2;
SELECT count(*) AS cadastros, count(DISTINCT lower(trim("Email"))) AS emails_normalizados
FROM "Usuarios";
COMMIT;
