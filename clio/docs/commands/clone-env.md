# clone-env

## Name

clone-env - Install on one environment the packages it lacks from another

## Description

Pulls the source packages the target does not have, matched by name, packs them
into one combined archive and installs it on the target with push-pkg. Packages
both environments have are left alone, whatever their version, and differences
in settings and features are not applied. The combined archive can carry several
apps; see `--allow-packages-only-backup`.

When a package is not pulled from the source, or the installation on the target
fails, the command stops with an error naming the package or the environments;
the reason is on the error line pull-pkg or push-pkg printed before it.

Aliases: `clone`, `clone-environment`.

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

-m, --maintainer <NAMES>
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
Install on test the packages of dev it does not have
```

## See Also

show-diff - Compare two environments
push-pkg - Install a package

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#clone-env)
