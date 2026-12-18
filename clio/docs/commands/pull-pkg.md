# pull-pkg

## Command Type

    CI/CD commands

## Name

pull-pkg - download package to local file system from default a web application

## Description

pull-pkg command can be used in CI/CD pipeline or in development
when you need download package from a web application (website).

When the download fails - the site is not running, or it rejects the login -
the command prints `Download packages (<NAME>) not completed.` followed by an
`[ERR]` line with the reason, and exits with `1`.

Over MCP, call `download-package` through `clio-run` instead: it takes the package names, an absolute
`destination-folder` and a bare `file-name`, writes one new zip there and returns its path, size and SHA-256.

## Prerequisites

The default download path uses the core PackageInstallerService and does **not** require cliogate.

The `--async` option requires the cliogate package to be installed on the target Creatio environment.
If cliogate is not installed, an `--async` download displays an error and exits.
Install or update cliogate with `clio install-gate -e <ENVIRONMENT_NAME>`.

## Synopsis

```bash
clio pull-pkg <PACKAGE_NAME>
```

## Options

```bash
Package name (pos. 0)	Name of package for download

--uri                   -u          Application uri

--Password              -p          User password

--Login                 -l          User login (administrator permission required)

--Environment           -e          Environment name

--Maintainer            -m          Maintainer name
```

## Example

```bash
clio pull-pkg <PACKAGE_NAME>
pull-pkg package to local file system from default application

clio pull-pkg <PACKAGE_NAME> -e <ENVIRONMENT_NAME>
pull-pkg package to local file system from non default application
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#pull-pkg)
