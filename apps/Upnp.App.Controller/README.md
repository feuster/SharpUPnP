# SharpUPnP controller

A control point: finds media servers and renderers, browses and plays.

```
Upnp.App.Controller                         interactive
Upnp.App.Controller discover
Upnp.App.Controller browse <server> [id]
Upnp.App.Controller play <renderer> <server> <id>
Upnp.App.Controller pause|stop|status <renderer>
Upnp.App.Controller volume <renderer> [0-100]
Upnp.App.Controller watch <renderer>        print its events
```

These are all arguments. Anything else prints the usage and ends with exit code 2; an error ends with 1.
`[id]` is the folder to list, the root by default; `volume` without a number only shows it.

A search for devices takes a few seconds. `<server>` and `<renderer>` are the description URLs that `discover` prints.

The renderer fetches the media from the server itself; the controller only tells it what to play. On Windows the
firewall may ask for permission the first time, so that devices can answer the search.
