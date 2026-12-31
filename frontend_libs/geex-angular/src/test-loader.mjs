export async function resolve(specifier, context, nextResolve) {
  // Use this workspace's public entry even when an extension has another installed copy.
  if (specifier === "@geexcode/geex-angular") return nextResolve(specifier, { ...context, parentURL: import.meta.url });
  try {
    return await nextResolve(specifier, context);
  } catch (error) {
    // kiwi-intl 1.2 omits the JS extension in relative imports resolved by Angular's bundler.
    if (error.code === "ERR_MODULE_NOT_FOUND" && context.parentURL?.includes("/kiwi-intl/") && specifier.startsWith("./")) {
      return nextResolve(specifier + ".js", context);
    }
    throw error;
  }
}
