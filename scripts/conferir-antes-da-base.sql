-- Só leitura. Rodar no PostgreSQL ANTES de o app marcar a linha de base das migrations.
-- Cada bloco deve voltar 0. Qualquer outro número precisa de decisão antes de publicar.
SELECT 'e-mails repetidos' AS conferencia, COUNT(*) AS casos FROM (
    SELECT lower("Email") FROM "UserProfiles" WHERE "Email" <> '' GROUP BY lower("Email") HAVING COUNT(*) > 1) x
UNION ALL
SELECT 'contas da equipe com e-mail repetido', COUNT(*) FROM (
    SELECT lower("Email") FROM "UserProfiles" WHERE "Role" = 'admin' GROUP BY lower("Email") HAVING COUNT(*) > 1) x
UNION ALL
SELECT 'pedidos sem itens', COUNT(*) FROM "Orders" o
    WHERE NOT EXISTS (SELECT 1 FROM "OrderLineItems" l WHERE l."OrderId" = o."Id")
UNION ALL
SELECT 'itens sem pedido', COUNT(*) FROM "OrderLineItems" l
    WHERE NOT EXISTS (SELECT 1 FROM "Orders" o WHERE o."Id" = l."OrderId")
UNION ALL
SELECT 'pedidos com total negativo', COUNT(*) FROM "Orders" WHERE "Total" < 0
UNION ALL
SELECT 'pagos sem data de pagamento', COUNT(*) FROM "Orders" WHERE "PaymentStatus" = 'paid' AND "PaidAtUtc" IS NULL
UNION ALL
SELECT 'produtos com estoque negativo', COUNT(*) FROM "Products" WHERE "Stock" < 0;
