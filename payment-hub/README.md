# Payment Hub

ASP.NET Core 8 + local PostgreSQL (tables created in pgAdmin). Sends payments to the Core Bank,
stores every transaction, copies approved ones into `success_transactions`, and gives admins a
login-protected dashboard.

## Folder layout
```
payment-hub/
├─ db/pgadmin-setup.sql        Run this in pgAdmin (creates all 4 tables)
├─ docs/ARCHITECTURE.md        Flow diagram, tables, endpoints
└─ src/PaymentHub/
   ├─ Program.cs               Services, cookie auth, rate limiting
   ├─ Domain/                  PaymentTransaction, SuccessTransaction, AdminUser, BankProvider
   ├─ Data/                    HubDbContext, AdminSeeder
   ├─ Contracts/               Bank wire contract, customer contract, admin contract
   ├─ Services/                BankClient, PaymentService, KeyManagementService, MasterKeyCipher, ApiKeyHasher
   ├─ Background/              PendingTransactionReconciler (timeout recovery)
   ├─ Controllers/             Payments (public), AdminAuth, AdminTransactions, BankWebhook
   └─ wwwroot/                 index.html (pay), login.html, admin.html
```

## Setup
1. In pgAdmin create database `payment_hub`, open Query Tool on it and run `db/pgadmin-setup.sql`.
   (Database already created earlier? Run only `db/pgadmin-key-management.sql`: it adds the 3 key tables.)
2. In `src/PaymentHub` store the secrets (nothing secret is committed):
   ```
   dotnet user-secrets set "ConnectionStrings:HubDb" "Host=localhost;Port=5432;Database=payment_hub;Username=postgres;Password=YOUR_PG_PASSWORD"
   dotnet user-secrets set "BankKeys:CBANK" "KEY_FROM_BANK_DEVELOPER"
   dotnet user-secrets set "AdminSeed:Password" "A-strong-admin-password"
   dotnet user-secrets set "Kms:MasterKey" "<32 random bytes as Base64, see below>"
   ```
   Generate the master key once (PowerShell) and keep a backup. If it is lost, stored bank keys cannot be decrypted:
   ```
   $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b)
   ```
3. Run from Visual Studio (or `dotnet run`). The first admin (`admin`) is created automatically.
4. Admin > **API Keys** tab: save the bank's key (encrypted), issue Hub keys for the bank, rotate or revoke them.
5. Pay page: `/`  ·  Admin login: `/login.html`  ·  Dashboard: `/admin.html`
