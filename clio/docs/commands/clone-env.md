# clone-env

## Name

clone-env - Install the packages that differ in one environment on another

## Description

Compares the source and target environments, pulls the source packages that
differ, packs them into one combined archive and installs it on the target
with push-pkg. The combined archive often carries several apps; see
`--allow-packages-only-backup`.

When a package is not pulled from the source, or the installation on the
target fails, the command stops with an error that names the reason.

## Synopsis

```bash
clio clone-env --source <SOURCE_ENVIRONMENT> --target <TARGET_ENVIRONMENT> [options]
```

## Options

```bash
--source <SOURCE_ENVIRONMENT>
Registered environment to take the packages from (required)

--target <TARGET_ENVIRONMENT>
Registered environment to install them on (required)

--working-directory <PATH>
Folder for the comparison file and the archives, kept after the run. Without
it clio uses a temporary folder and deletes it

--maintainer <NAMES>
Clone only the packages of these maintainers (comma-separated)

--exclude-maintainer <NAMES>
Skip the packages of these maintainers (comma-separated); not with
--maintainer

--allow-packages-only-backup <true|false>
When Creatio refuses the app-aware backup of the combined archive with
ValidateException, as it does when its packages carry more than one app's
descriptor, back up the packages only and install; only when explicitly set to
true. restore-configuration cannot put those apps' installed-app records back
from that backup
```

## Examples

```bash
clio clone-env --source dev --target test
Install the packages that differ in dev on test
```

## See Also

show-diff - Compare two environments
push-pkg - Install a package

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#clone-env)
