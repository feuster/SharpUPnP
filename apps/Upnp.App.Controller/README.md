# SharpUPnP controller

A control point: finds media servers and renderers, browses and plays. There are two programs: a window
(`Upnp.App.Controller.Gui`) and the command line one described further below.

## Window

Choose a **Server** and a **Renderer** at the top; **Search again** looks for devices anew. A double click or Enter opens
a folder or plays a file on the renderer, **Back** leads up. At the bottom: position, Play or Pause, Stop, Mute, volume
and what the renderer says it does; it is asked once a second. Space plays or pauses, Ctrl+M mutes, Ctrl+Up and
Ctrl+Down change the volume.

When a file has played to its end, the next one of the list follows; **Stop** ends that. **Search** looks for a
word in the titles of the whole server. The first server found is preselected; a renderer only if it is the only one, so that nothing
plays in a room you did not choose.
On Windows the firewall may ask for permission the first time, so that devices can answer the search.

## Command line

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
