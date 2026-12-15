# install-application

## Command Type

    CI/CD commands

## Name

install-application - Install an application package into a Creatio environment

## Description

The install-application command installs an application package file into
a Creatio environment. It supports registered environments and direct
connection arguments inherited from EnvironmentOptions.

Before it installs, clio asks Creatio to back up the packages the archive will
change (CreateBackup), so that restore-configuration can restore them. That
backup also records the installed app the archive upgrades - its record, status
and package links - so restore-configuration puts the app back as it was. When
Creatio refuses it, the installation stops. Creatio refuses it with
ValidateException for an archive whose packages carry more than one app's
descriptor, among other validation failures; on that refusal
--allow-packages-only-backup true makes clio back up the packages only
(CreatePackageBackup) instead and install, and restore-configuration then cannot
put those apps' records back.

The installation stops with exit code 1 when Creatio does not confirm the
backup: Creatio answers that the backup failed, and the [ERR] line gives its
reason; the answer is not a response of the service, reports success under a
status outside 2xx, or comes after a redirect; or the request itself fails.
Pass --skip-backup true to install without one; restore-configuration then
restores the latest backup there is, from before an earlier installation.

## Synopsis

```bash
clio install-application <NAME> [options]
```

## Aliases

push-app, install-app

## Options

```bash
Name (pos. 0)            Application package path or name

--ReportPath             -r          Optional path to the installation log file

--check-compilation-errors           Check compilation errors during installation

--skip-backup                        Skip package backup before install when explicitly set to true

--allow-packages-only-backup         Back up the packages only when Creatio refuses the app-aware backup with ValidateException, as it does for an archive whose packages carry more than one app's descriptor, and install; only when explicitly set to true

--uri                    -u          Application uri

--Password               -p          User password

--Login                  -l          User login (administrator permission required)

--Environment            -e          Environment name

--Maintainer             -m          Maintainer name
```

## Exit Codes

```bash
0    Application installed successfully. Schemas the platform skipped because they
     were modified on the environment are reported as [WAR] warnings and keep this
     code, provided nothing else in the run failed.
1    General installation failure, a backup Creatio did not confirm, or an
     application FOLDER refused before upload because a folder under Schemas/
     or Data/ has no descriptor.json (the error names each such folder).
     "not confirmed" in the error: the environment gave no verdict (a 5xx, a
     timeout or a broken connection) and may still be installing, so check it
     before installing again
5    Creatio reported InvalidGZipArchiveException for an invalid or corrupted GZip archive
```

## Example

```bash
clio install-application C:\Packages\application.gz -e dev
install an application package into the registered dev environment

clio install-application C:\Packages\application.gz --check-compilation-errors true -e dev
install an application package and stop when compilation errors are detected

clio install-application C:\Packages\application.gz -r install.log -u https://my-creatio
install an application package and write the command report to install.log

clio install-application C:\Packages\application.gz --skip-backup true -e dev
install an application package without the backup Creatio otherwise makes first
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#install-application)
