# Apolon — Patient Records Management API

## Project Overview

Apolon is a RESTful Web API built with ASP.NET Core for managing patient medical records. It provides CRUD operations for patients, checkups, medications, prescriptions, and insurance information using Entity Framework Core with PostgreSQL.

**Technologies:** C#, .NET, ASP.NET Core, Entity Framework Core, PostgreSQL  
**Architecture:** Controller → Repository → DbContext → PostgreSQL  

---

## Architecture

```
Controllers (API endpoints)
    |
    v
Repositories (data access layer)
    |
    v
AppDbContext (EF Core)
    |
    v
PostgreSQL Database (ormdb)
```

---

## Data Model

### Patient
| Field | Type | Constraints |
|-------|------|-------------|
| Id | int (PK) | Auto-increment |
| FirstName | string | Required, max 100 |
| LastName | string | Required, max 100 |
| DateOfBirth | DateOnly | |
| Email | string? | max 200 |
| Phone | string? | max 50 |

**Relationships:**
- 1-to-many with Checkups
- 1-to-many with Prescriptions
- 1-to-1 with InsuranceInfo (cascade delete)

### Checkup
| Field | Type | Constraints |
|-------|------|-------------|
| Id | int (PK) | Auto-increment |
| PatientId | int (FK) | Required |
| CheckupType | string (enum) | Max 10, stored as string |
| CheckupDate | DateTime | Default: NOW() |

### CheckupType (enum)
- BASIC, STANDARD, PREMIUM

### Medication
| Field | Type | Constraints |
|-------|------|-------------|
| Id | int (PK) | Auto-increment |
| Name | string | Required, max 200 |
| Dosage | string | Required, max 100 |
| Manufacturer | string? | max 200 |

### Prescription
| Field | Type | Constraints |
|-------|------|-------------|
| Id | int (PK) | Auto-increment |
| PatientId | int (FK) | Required |
| MedicationId | int (FK) | Required |
| PrescribedDate | DateTime | Default: NOW() |
| DurationDays | int | Default: 30 |
| Notes | string? | |

### InsuranceInfo
| Field | Type | Constraints |
|-------|------|-------------|
| Id | int (PK) | Auto-increment |
| PatientId | int (FK) | Unique, FK to Patient |
| Provider | string | Required, max 200 |
| PolicyNumber | string | Required, max 100, unique |
| CoverageType | string? | max 100 |
| ValidFrom | DateOnly | |
| ValidUntil | DateOnly | |

---

## API Endpoints

### Patients
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/patients` | List all patients |
| GET | `/api/patients/{id}` | Get patient by ID |
| POST | `/api/patients` | Create patient |
| PUT | `/api/patients/{id}` | Update patient |
| DELETE | `/api/patients/{id}` | Delete patient |

### Checkups
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/checkups/patient/{patientId}` | List checkups for patient |
| GET | `/api/checkups/{id}` | Get checkup by ID |
| POST | `/api/checkups` | Create checkup |
| PUT | `/api/checkups/{id}` | Update checkup |
| DELETE | `/api/checkups/{id}` | Delete checkup |

### Medications
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/medications` | List all medications |
| GET | `/api/medications/{id}` | Get medication by ID |
| POST | `/api/medications` | Create medication |
| PUT | `/api/medications/{id}` | Update medication |
| DELETE | `/api/medications/{id}` | Delete medication |

### Prescriptions
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/prescriptions/patient/{patientId}` | List prescriptions for patient |
| GET | `/api/prescriptions/{id}` | Get prescription by ID |
| POST | `/api/prescriptions` | Create prescription |
| PUT | `/api/prescriptions/{id}` | Update prescription |
| DELETE | `/api/prescriptions/{id}` | Delete prescription |

### Insurance Info
| Method | Endpoint | Description |
|--------|----------|-------------|
| GET | `/api/insurance/patient/{patientId}` | Get insurance for patient |
| GET | `/api/insurance/{id}` | Get insurance by ID |
| POST | `/api/insurance` | Create insurance |
| PUT | `/api/insurance/{id}` | Update insurance |
| DELETE | `/api/insurance/{id}` | Delete insurance |

---

## Repository Pattern

Each entity has a corresponding repository interface and implementation:

| Entity | Interface | Implementation |
|--------|-----------|---------------|
| Patient | `IPatientRepository` | `PatientRepository` |
| Checkup | `ICheckupRepository` | `CheckupRepository` |
| Medication | `IMedicationRepository` | `MedicationRepository` |
| Prescription | `IPrescriptionRepository` | `PrescriptionRepository` |
| InsuranceInfo | `IInsuranceInfoRepository` | `InsuranceInfoRepository` |

Repositories are registered with `AddScoped` in Program.cs and injected into controllers.

---

## Database

### PostgreSQL (Docker)
```bash
# Already running as container "postgres" on port 5432
# Database: ormdb
# User: ntose
# Password: 1895
```

### Connection String
```
Host=localhost;Port=5432;Database=ormdb;Username=ntose;Password=1895
```

### Migrations
Two migrations have been applied:
1. `20260609183100_InitialCreate` — Core tables
2. `20260609205743_AddDecimalFloatDefaultAndInsuranceInfo` — Decimal defaults + InsuranceInfo

EF Core automatically applies migrations on startup via `db.Database.Migrate()`.

---

## Running the Application

### Prerequisites
- .NET SDK (8.0 or later)
- PostgreSQL running on port 5432

### From terminal
```bash
cd ORM\ORM
dotnet run
```

### With Docker
```bash
docker compose up -d
```

The API is available at `http://localhost:8080` with OpenAPI/Swagger at `/openapi/v1.json`.

---

## Testing

### Unit Test Project (`ORM.Tests`)
The test project uses xUnit and covers:

**Connection Tests:**
- PostgreSQL connection string validation
- Database connectivity verification

**Controller Tests:**
- PatientsController CRUD operations
- InsuranceInfoController CRUD operations

**Edge Case Tests:**
- Null handling (edge case directory)

Run tests:
```bash
cd ORM.Tests
dotnet test
```

---

## Project Structure

```
ORM/
  Program.cs              Entry point, DI, middleware
  appsettings.json        Configuration
  appsettings.Development.json  Dev overrides
  Dockerfile              Container build
  docker-compose.yml      PostgreSQL + web service
  Data/
    AppDbContext.cs        EF Core context
  Models/
    Patient.cs
    Checkup.cs + CheckupType.cs
    Medication.cs
    Prescription.cs
    InsuranceInfo.cs
  Controllers/
    PatientsController.cs
    CheckupsController.cs
    MedicationsController.cs
    PrescriptionsController.cs
    InsuranceInfoController.cs
  Repositories/
    IPatientRepository.cs + PatientRepository.cs
    ICheckupRepository.cs + CheckupRepository.cs
    IMedicationRepository.cs + MedicationRepository.cs
    IPrescriptionRepository.cs + PrescriptionRepository.cs
    IInsuranceInfoRepository.cs + InsuranceInfoRepository.cs
  Migrations/             EF Core migrations
  ORM.Tests/              Unit test project
```
