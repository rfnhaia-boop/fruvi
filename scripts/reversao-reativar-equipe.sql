-- Rodar só depois de a versão com permissões estar de volta no ar.
BEGIN;
UPDATE "UserProfiles" SET "Role" = 'admin', "TokenVersion" = "TokenVersion" + 1
    WHERE "Id" IN (SELECT "UserId" FROM "RollbackStaffSuspended")
      AND EXISTS (SELECT 1 FROM "StaffMembers" m WHERE m."UserId" = "UserProfiles"."Id" AND m."Active");
DROP TABLE "RollbackStaffSuspended";
COMMIT;
