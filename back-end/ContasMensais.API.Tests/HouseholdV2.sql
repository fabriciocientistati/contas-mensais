-- Referência para testes isolados: --schema postgresql new da versão privada com e-mail, antes dos espaços.
BEGIN;
CREATE TABLE "Contas" (
    "Id" uuid NOT NULL,
    "Nome" text NOT NULL,
    "Ano" integer NOT NULL,
    "Mes" integer NOT NULL,
    "Paga" boolean NOT NULL,
    "DataVencimento" date NOT NULL,
    "ValorParcela" numeric NOT NULL,
    "QuantidadeParcelas" integer NOT NULL,
    CONSTRAINT "PK_Contas" PRIMARY KEY ("Id")
);

CREATE TABLE "Receitas" (
    "Id" uuid NOT NULL,
    "Ano" integer NOT NULL,
    "Mes" integer NOT NULL,
    "ValorTotal" numeric NOT NULL,
    "AtualizadoEm" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Receitas" PRIMARY KEY ("Id")
);

CREATE TABLE "Usuarios" (
    "Id" uuid NOT NULL,
    "Email" text NOT NULL,
    "PasswordHash" text NOT NULL,
    "Nome" text NOT NULL,
    "CriadoEm" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Usuarios" PRIMARY KEY ("Id")
);

CREATE TABLE "Categories" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "Name" text NOT NULL,
    "Color" text NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_Categories" PRIMARY KEY ("Id"),
    CONSTRAINT "AK_Categories_OwnerId_Id" UNIQUE ("OwnerId", "Id"),
    CONSTRAINT "FK_Categories_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "FinanceRequests" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "RequestId" uuid NOT NULL,
    "Fingerprint" text NOT NULL,
    "Status" integer NOT NULL,
    "Response" text,
    "RecordedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_FinanceRequests" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_FinanceRequests_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "Goals" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "Name" text NOT NULL,
    "Kind" text NOT NULL,
    "TargetCents" bigint NOT NULL,
    "CurrentCents" bigint NOT NULL,
    "DueDate" date,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_Goals" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Goals_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "Invitations" (
    "CodeHash" text NOT NULL,
    "IssuerId" uuid NOT NULL,
    "Email" text NOT NULL,
    "ExpiresUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Invitations" PRIMARY KEY ("CodeHash"),
    CONSTRAINT "FK_Invitations_Usuarios_IssuerId" FOREIGN KEY ("IssuerId") REFERENCES "Usuarios" ("Id") ON DELETE CASCADE
);

CREATE TABLE "MailDeliveries" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "LocalDay" date NOT NULL,
    "Status" text NOT NULL,
    "Code" text NOT NULL,
    "Attempts" integer NOT NULL,
    "UpdatedAtUtc" timestamp with time zone NOT NULL,
    "NextAttemptUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_MailDeliveries" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_MailDeliveries_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "MailPreferences" (
    "OwnerId" uuid NOT NULL,
    "Enabled" boolean NOT NULL,
    "Hour" integer NOT NULL,
    "DaysBefore" integer NOT NULL,
    "IncludeLegacy" boolean NOT NULL,
    "VerifiedEmail" text,
    "PendingEmail" text,
    "CodeHash" text,
    "CodeSalt" text,
    "PendingUntilUtc" timestamp with time zone,
    "RequestedAtUtc" timestamp with time zone,
    "Failures" integer NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_MailPreferences" PRIMARY KEY ("OwnerId"),
    CONSTRAINT "FK_MailPreferences_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "Memberships" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "UserId" uuid,
    "Email" text NOT NULL,
    "Role" text NOT NULL,
    "CodeHash" text,
    "ExpiresUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Memberships" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Memberships_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Memberships_Usuarios_UserId" FOREIGN KEY ("UserId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "Profiles" (
    "UserId" uuid NOT NULL,
    "Active" boolean NOT NULL,
    "TimeZone" text NOT NULL,
    "DeletionRequestedUtc" timestamp with time zone,
    "RecoveryHash" text,
    "Version" integer NOT NULL,
    "SessionGeneration" integer NOT NULL,
    CONSTRAINT "PK_Profiles" PRIMARY KEY ("UserId"),
    CONSTRAINT "FK_Profiles_Usuarios_UserId" FOREIGN KEY ("UserId") REFERENCES "Usuarios" ("Id") ON DELETE CASCADE
);

CREATE TABLE "ReminderPreferences" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "UserId" uuid NOT NULL,
    "Enabled" boolean NOT NULL,
    "DaysBefore" integer NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_ReminderPreferences" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_ReminderPreferences_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ReminderPreferences_Usuarios_UserId" FOREIGN KEY ("UserId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "Sessions" (
    "Id" text NOT NULL,
    "UserId" uuid NOT NULL,
    "Generation" integer NOT NULL,
    "ExpiresUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Sessions" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Sessions_Usuarios_UserId" FOREIGN KEY ("UserId") REFERENCES "Usuarios" ("Id") ON DELETE CASCADE
);

CREATE TABLE "Wallets" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "Name" text NOT NULL,
    "Kind" text NOT NULL,
    "OpeningCents" bigint NOT NULL,
    "OpeningDate" date NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_Wallets" PRIMARY KEY ("Id"),
    CONSTRAINT "AK_Wallets_OwnerId_Id" UNIQUE ("OwnerId", "Id"),
    CONSTRAINT "FK_Wallets_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT
);

CREATE TABLE "Budgets" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "CategoryId" uuid NOT NULL,
    "Month" date NOT NULL,
    "LimitCents" bigint NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_Budgets" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Budgets_Categories_OwnerId_CategoryId" FOREIGN KEY ("OwnerId", "CategoryId") REFERENCES "Categories" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE TABLE "Cards" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "WalletId" uuid NOT NULL,
    "Name" text NOT NULL,
    "LimitCents" bigint NOT NULL,
    "ClosingDay" integer NOT NULL,
    "DueDay" integer NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_Cards" PRIMARY KEY ("Id"),
    CONSTRAINT "AK_Cards_OwnerId_Id" UNIQUE ("OwnerId", "Id"),
    CONSTRAINT "FK_Cards_Wallets_OwnerId_WalletId" FOREIGN KEY ("OwnerId", "WalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE TABLE "EntrySeries" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "SeriesKind" text NOT NULL,
    "Kind" text NOT NULL,
    "Description" text NOT NULL,
    "AmountCents" bigint NOT NULL,
    "CategoryId" uuid,
    "WalletId" uuid,
    "Anchor" date NOT NULL,
    "AnchorCompetence" date,
    "AnchorNumber" integer NOT NULL,
    "NextNumber" integer NOT NULL,
    "EndDate" date,
    "Count" integer,
    "Ended" boolean NOT NULL,
    "Version" integer NOT NULL,
    CONSTRAINT "PK_EntrySeries" PRIMARY KEY ("Id"),
    CONSTRAINT "AK_EntrySeries_OwnerId_Id" UNIQUE ("OwnerId", "Id"),
    CONSTRAINT "FK_EntrySeries_Categories_OwnerId_CategoryId" FOREIGN KEY ("OwnerId", "CategoryId") REFERENCES "Categories" ("OwnerId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_EntrySeries_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_EntrySeries_Wallets_OwnerId_WalletId" FOREIGN KEY ("OwnerId", "WalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE TABLE "Transfers" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "FromWalletId" uuid NOT NULL,
    "ToWalletId" uuid NOT NULL,
    "AmountCents" bigint NOT NULL,
    "Date" date NOT NULL,
    "ActorId" uuid NOT NULL,
    "RecordedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_Transfers" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_Transfers_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Transfers_Wallets_OwnerId_FromWalletId" FOREIGN KEY ("OwnerId", "FromWalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Transfers_Wallets_OwnerId_ToWalletId" FOREIGN KEY ("OwnerId", "ToWalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE TABLE "CardPurchases" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "CardId" uuid NOT NULL,
    "PurchaseDate" date NOT NULL,
    "ReversedDate" date,
    "ActorId" uuid NOT NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_CardPurchases" PRIMARY KEY ("Id"),
    CONSTRAINT "AK_CardPurchases_OwnerId_CardId_Id" UNIQUE ("OwnerId", "CardId", "Id"),
    CONSTRAINT "FK_CardPurchases_Cards_OwnerId_CardId" FOREIGN KEY ("OwnerId", "CardId") REFERENCES "Cards" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE TABLE "Entries" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "Kind" text NOT NULL,
    "Description" text NOT NULL,
    "AmountCents" bigint NOT NULL,
    "DueDate" date NOT NULL,
    "Competence" date,
    "CategoryId" uuid,
    "WalletId" uuid,
    "SeriesId" uuid,
    "Installment" integer,
    "InstallmentCount" integer,
    "ContractCents" bigint,
    "SeriesKind" text,
    "Cancelled" boolean NOT NULL,
    "PaidDate" date,
    "PaidWalletId" uuid,
    "CardId" uuid,
    "PurchaseId" uuid,
    "ExternalKey" character varying(64),
    "Version" integer NOT NULL,
    CONSTRAINT "PK_Entries" PRIMARY KEY ("Id"),
    CONSTRAINT "AK_Entries_OwnerId_Id" UNIQUE ("OwnerId", "Id"),
    CONSTRAINT "FK_Entries_CardPurchases_OwnerId_CardId_PurchaseId" FOREIGN KEY ("OwnerId", "CardId", "PurchaseId") REFERENCES "CardPurchases" ("OwnerId", "CardId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Entries_Categories_OwnerId_CategoryId" FOREIGN KEY ("OwnerId", "CategoryId") REFERENCES "Categories" ("OwnerId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Entries_EntrySeries_OwnerId_SeriesId" FOREIGN KEY ("OwnerId", "SeriesId") REFERENCES "EntrySeries" ("OwnerId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Entries_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Entries_Wallets_OwnerId_PaidWalletId" FOREIGN KEY ("OwnerId", "PaidWalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Entries_Wallets_OwnerId_WalletId" FOREIGN KEY ("OwnerId", "WalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE TABLE "EntryEvents" (
    "Id" uuid NOT NULL,
    "OwnerId" uuid NOT NULL,
    "EntryId" uuid NOT NULL,
    "ActorId" uuid NOT NULL,
    "Action" text NOT NULL,
    "Kind" text NOT NULL,
    "Description" text NOT NULL,
    "AmountCents" bigint NOT NULL,
    "DueDate" date NOT NULL,
    "Date" date NOT NULL,
    "WalletId" uuid,
    "DeltaCents" bigint NOT NULL,
    "Version" integer NOT NULL,
    "RecordedAt" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_EntryEvents" PRIMARY KEY ("Id"),
    CONSTRAINT "FK_EntryEvents_Entries_OwnerId_EntryId" FOREIGN KEY ("OwnerId", "EntryId") REFERENCES "Entries" ("OwnerId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_EntryEvents_Usuarios_OwnerId" FOREIGN KEY ("OwnerId") REFERENCES "Usuarios" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_EntryEvents_Wallets_OwnerId_WalletId" FOREIGN KEY ("OwnerId", "WalletId") REFERENCES "Wallets" ("OwnerId", "Id") ON DELETE RESTRICT
);

CREATE INDEX "IX_Budgets_OwnerId_CategoryId" ON "Budgets" ("OwnerId", "CategoryId");

CREATE UNIQUE INDEX "IX_Budgets_OwnerId_Month_CategoryId" ON "Budgets" ("OwnerId", "Month", "CategoryId");

CREATE UNIQUE INDEX "IX_Cards_OwnerId_Name" ON "Cards" ("OwnerId", "Name");

CREATE INDEX "IX_Cards_OwnerId_WalletId" ON "Cards" ("OwnerId", "WalletId");

CREATE UNIQUE INDEX "IX_Categories_OwnerId_Name" ON "Categories" ("OwnerId", "Name");

CREATE INDEX "IX_Entries_OwnerId_CardId_DueDate" ON "Entries" ("OwnerId", "CardId", "DueDate");

CREATE INDEX "IX_Entries_OwnerId_CardId_PurchaseId" ON "Entries" ("OwnerId", "CardId", "PurchaseId");

CREATE INDEX "IX_Entries_OwnerId_CategoryId" ON "Entries" ("OwnerId", "CategoryId");

CREATE INDEX "IX_Entries_OwnerId_DueDate" ON "Entries" ("OwnerId", "DueDate");

CREATE UNIQUE INDEX "IX_Entries_OwnerId_ExternalKey" ON "Entries" ("OwnerId", "ExternalKey");

CREATE INDEX "IX_Entries_OwnerId_PaidWalletId" ON "Entries" ("OwnerId", "PaidWalletId");

CREATE UNIQUE INDEX "IX_Entries_OwnerId_PurchaseId_Installment" ON "Entries" ("OwnerId", "PurchaseId", "Installment");

CREATE UNIQUE INDEX "IX_Entries_OwnerId_SeriesId_Installment" ON "Entries" ("OwnerId", "SeriesId", "Installment");

CREATE INDEX "IX_Entries_OwnerId_WalletId" ON "Entries" ("OwnerId", "WalletId");

CREATE INDEX "IX_EntryEvents_OwnerId_Date" ON "EntryEvents" ("OwnerId", "Date");

CREATE INDEX "IX_EntryEvents_OwnerId_EntryId" ON "EntryEvents" ("OwnerId", "EntryId");

CREATE INDEX "IX_EntryEvents_OwnerId_WalletId" ON "EntryEvents" ("OwnerId", "WalletId");

CREATE INDEX "IX_EntrySeries_OwnerId_CategoryId" ON "EntrySeries" ("OwnerId", "CategoryId");

CREATE INDEX "IX_EntrySeries_OwnerId_WalletId" ON "EntrySeries" ("OwnerId", "WalletId");

CREATE UNIQUE INDEX "IX_FinanceRequests_OwnerId_RequestId" ON "FinanceRequests" ("OwnerId", "RequestId");

CREATE INDEX "IX_Goals_OwnerId" ON "Goals" ("OwnerId");

CREATE UNIQUE INDEX "IX_Invitations_Email" ON "Invitations" ("Email");

CREATE INDEX "IX_Invitations_IssuerId" ON "Invitations" ("IssuerId");

CREATE UNIQUE INDEX "IX_MailDeliveries_OwnerId_LocalDay" ON "MailDeliveries" ("OwnerId", "LocalDay");

CREATE INDEX "IX_MailDeliveries_Status_UpdatedAtUtc" ON "MailDeliveries" ("Status", "UpdatedAtUtc");

CREATE INDEX "IX_MailPreferences_Enabled_OwnerId" ON "MailPreferences" ("Enabled", "OwnerId");

CREATE UNIQUE INDEX "IX_Memberships_CodeHash" ON "Memberships" ("CodeHash");

CREATE UNIQUE INDEX "IX_Memberships_OwnerId_Email" ON "Memberships" ("OwnerId", "Email");

CREATE UNIQUE INDEX "IX_Memberships_OwnerId_UserId" ON "Memberships" ("OwnerId", "UserId");

CREATE INDEX "IX_Memberships_UserId" ON "Memberships" ("UserId");

CREATE UNIQUE INDEX "IX_ReminderPreferences_OwnerId_UserId" ON "ReminderPreferences" ("OwnerId", "UserId");

CREATE INDEX "IX_ReminderPreferences_UserId" ON "ReminderPreferences" ("UserId");

CREATE INDEX "IX_Sessions_ExpiresUtc" ON "Sessions" ("ExpiresUtc");

CREATE INDEX "IX_Sessions_UserId" ON "Sessions" ("UserId");

CREATE INDEX "IX_Transfers_OwnerId_Date" ON "Transfers" ("OwnerId", "Date");

CREATE INDEX "IX_Transfers_OwnerId_FromWalletId" ON "Transfers" ("OwnerId", "FromWalletId");

CREATE INDEX "IX_Transfers_OwnerId_ToWalletId" ON "Transfers" ("OwnerId", "ToWalletId");

CREATE UNIQUE INDEX "IX_Usuarios_Email" ON "Usuarios" ("Email");

CREATE UNIQUE INDEX "IX_Wallets_OwnerId_Name" ON "Wallets" ("OwnerId", "Name");

COMMIT;
