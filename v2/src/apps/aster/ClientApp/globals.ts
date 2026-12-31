// The embedded QuickJS runtime has ECMAScript built-ins but no browser APIs.
import 'core-js/actual/url'
import 'core-js/actual/url-search-params'
import 'core-js/actual/atob'
import 'core-js/actual/btoa'
import 'core-js/actual/queue-microtask'
import 'core-js/actual/structured-clone'

// Inertia checks ordinary props against these constructors with instanceof.
for (const name of ['FormData', 'Blob', 'File', 'FileList']) {
  Reflect.set(globalThis, name, function browserOnly() {
    throw new Error(`${name} requires a browser`)
  })
}
