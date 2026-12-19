-- Rodar ANTES de voltar para uma versão sem permissões (até o commit 9cf8d4d), que trata todo "admin"
-- como acesso total. Suspende a entrada de todos, menos o proprietário, e derruba as sessões abertas.
-- Não apaga nada: StaffMembers, auditoria e ajustes ficam como estão.
BEGIN;
CREATE TABLE IF NOT EXISTS "RollbackStaffSuspended" ("UserId" text PRIMARY KEY, "SuspendedAtUtc" timestamptz NOT NULL DEFAULT now());
INSERT INTO "RollbackStaffSuspended" ("UserId")
    SELECT u."Id" FROM "UserProfiles" u
    WHERE u."Role" = 'admin'
      AND NOT EXISTS (SELECT 1 FROM "StaffMembers" m WHERE m."UserId" = u."Id" AND m."Role" = 'owner' AND m."Active")
    ON CONFLICT DO NOTHING;
UPDATE "UserProfiles" SET "Role" = 'customer', "TokenVersion" = "TokenVersion" + 1
    WHERE "Id" IN (SELECT "UserId" FROM "RollbackStaffSuspended");
DELETE FROM "PushDevices" WHERE "Team" AND "UserId" IN (SELECT "UserId" FROM "RollbackStaffSuspended");
SELECT COUNT(*) AS suspensos FROM "RollbackStaffSuspended";
COMMIT;
