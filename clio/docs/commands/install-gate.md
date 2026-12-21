# install-gate

## Name

install-gate - Install clio API gateway package to Creatio environment

## Synopsis

```bash
clio install-gate [OPTIONS]
clio update-gate [OPTIONS]
clio gate [OPTIONS]
clio installgate [OPTIONS]
```

## Description

Installs the "cliogate" service package to a Creatio environment. This
package expands clio's capabilities by enabling advanced remote commands
and operations on the Creatio instance.

The cliogate package is required for:
- Workspace operations (push-workspace, restore-workspace)
- Advanced remote operations and extended API access
- Database and configuration management commands

The command automatically restarts the Creatio application after a
successful installation to apply the changes. A failed installation does not
restart the application.

Because the restart affects every connected user, an AI agent using clio's
MCP server must warn the user and ask before calling the `install-gate` tool.
Commands that need cliogate and find none (or an older version) refuse with a
message that names `install-gate` and says the install restarts the site. When
`restore-workspace` downloads core libraries or package dlls from a site
without cliogate, it skips the download and writes a warning with the same
text.

## Options

```bash
-e, --environment <ENVIRONMENT_NAME>
Target environment name from your configuration

Environment options (can be used instead of -e):
-u, --uri <URI>
Application URI

-l, --Login <LOGIN>
User login (administrator permission required)

-p, --Password <PASSWORD>
User password
```

## Examples

```bash
Install cliogate using configured environment:
clio install-gate -e dev

Install cliogate with direct credentials:
clio install-gate -u https://myapp.creatio.com -l administrator -p password

Update existing cliogate installation:
clio install-gate -e production

Using shortest alias:
clio gate -e demo
```

## Notes

- The command installs the version of cliogate bundled with your current
clio installation
- After a successful installation, the Creatio application will automatically restart
- Administrator permissions are required on the target environment
- On a Creatio web farm (for example a Kubernetes deployment managed by Creatio
Control Plane), register the environment on the shared application URL: the
installation runs in one session routed to the design node, as described for
[push-pkg](push-pkg.md#web-farms). On .NET Framework the restart that follows
the installation is sent from a separate session
- Use 'clio info --gate' to check the cliogate version included with clio
- Use 'clio get-info -e <ENV>' to verify the installed cliogate version

## See Also

push-workspace - Push workspace to environment
get-info - Get information about a Creatio instance
info - Display clio version information

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#install-gate)
