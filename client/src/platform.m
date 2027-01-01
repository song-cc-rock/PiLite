#import <AppKit/AppKit.h>
#import <SystemConfiguration/SystemConfiguration.h>
#import <WebKit/WebKit.h>

// The Tauri event loop is already exiting, so don't enqueue a new WebView dialog.
void pilite_install_error(const char *message) {
    @autoreleasepool {
        NSAlert *alert = [[NSAlert alloc] init];
        alert.alertStyle = NSAlertStyleWarning;
        alert.messageText = @"PiLite";
        alert.informativeText = [NSString stringWithUTF8String:message];
        [alert runModal];
    }
}

// Read the effective manual HTTP(S) routes, without launching scutil or fetching PAC scripts.
char *pilite_proxy_settings(void) {
    @autoreleasepool {
        NSDictionary *all = CFBridgingRelease(SCDynamicStoreCopyProxies(NULL));
        if (!all) return NULL;
        NSArray *keys = @[@"HTTPEnable", @"HTTPProxy", @"HTTPPort", @"HTTPSEnable",
                          @"HTTPSProxy", @"HTTPSPort", @"ExceptionsList"];
        NSDictionary *routes = [all dictionaryWithValuesForKeys:keys];
        NSData *data = [NSJSONSerialization dataWithJSONObject:routes options:0 error:nil];
        NSString *json = [[NSString alloc] initWithData:data encoding:NSUTF8StringEncoding];
        return json ? strdup(json.UTF8String) : NULL;
    }
}

// Use the store of the actual WKWebView, not a directory inferred from a URL.
void pilite_clear_web_cache(void *handle, void *ctx, void (*done)(void *)) {
    WKWebView *view = (__bridge WKWebView *)handle;
    NSSet *types = [NSSet setWithObjects:WKWebsiteDataTypeDiskCache, WKWebsiteDataTypeMemoryCache, nil];
    [view.configuration.websiteDataStore removeDataOfTypes:types modifiedSince:NSDate.distantPast
        completionHandler:^{ done(ctx); }];
}
