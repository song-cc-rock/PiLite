// Test the production web assets and native cache bridge in a disposable real
// WKWebView. No automation privileges, shared website data or test hooks in PiLite.
#import <AppKit/AppKit.h>
#import <WebKit/WebKit.h>

extern void pilite_clear_web_cache(void *, void *, void (*)(void *));

static void cleared(void *ctx) {
    WKWebView *view = (__bridge_transfer WKWebView *)ctx;
    [view evaluateJavaScript:@"window.cacheCleared()" completionHandler:nil];
}

@interface Smoke : NSObject <WKURLSchemeHandler, WKScriptMessageHandler>
@end
@implementation Smoke
- (void)webView:(WKWebView *)view startURLSchemeTask:(id<WKURLSchemeTask>)task {
    NSURL *url = task.request.URL;
    NSString *path = [url.path isEqualToString:@"/"] ? @"index.html" : url.path.lastPathComponent;
    if ([url.path hasPrefix:@"/assets/"]) path = [@"assets" stringByAppendingPathComponent:path];
    NSString *mime = @{@"html": @"text/html", @"css": @"text/css", @"js": @"text/javascript", @"svg": @"image/svg+xml", @"ttf": @"font/ttf"}[path.pathExtension];
    NSData *data = mime ? [NSData dataWithContentsOfFile:[@"dist/web" stringByAppendingPathComponent:path]] : nil;
    if (!data) { NSLog(@"Unexpected asset: %@", url); exit(1); }
    [task didReceiveResponse:[[NSURLResponse alloc] initWithURL:url MIMEType:mime expectedContentLength:data.length textEncodingName:@"utf-8"]];
    [task didReceiveData:data];
    [task didFinish];
}
- (void)webView:(WKWebView *)view stopURLSchemeTask:(id<WKURLSchemeTask>)task {}
- (void)userContentController:(WKUserContentController *)controller didReceiveScriptMessage:(WKScriptMessage *)message {
    if ([message.body hasPrefix:@"step:"]) { NSLog(@"%@", message.body); return; }
    if ([message.body isEqual:@"clear"]) {
        WKWebView *view = message.webView;
        pilite_clear_web_cache((__bridge void *)view, (__bridge_retained void *)view, cleared);
        return;
    }
    NSLog(@"WebKit: %@", message.body);
    exit([message.body isEqual:@"passed"] ? 0 : 1);
}
@end

int main(void) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
        Smoke *test = [Smoke new];
        WKWebViewConfiguration *config = [WKWebViewConfiguration new];
        config.websiteDataStore = WKWebsiteDataStore.nonPersistentDataStore;
        [config setURLSchemeHandler:test forURLScheme:@"tauri"];
        [config.userContentController addScriptMessageHandler:test name:@"qa"];
        NSString *js = [NSString stringWithContentsOfFile:@"tests/installed/webkit-check.js" encoding:NSUTF8StringEncoding error:nil];
        if (!js) return 1;
        [config.userContentController addUserScript:[[WKUserScript alloc] initWithSource:js injectionTime:WKUserScriptInjectionTimeAtDocumentStart forMainFrameOnly:YES]];
        __attribute__((objc_precise_lifetime)) WKWebView *view = [[WKWebView alloc] initWithFrame:NSMakeRect(0, 0, 850, 520) configuration:config];
        NSWindow *window = [[NSWindow alloc] initWithContentRect:view.frame styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        window.ignoresMouseEvents = YES;
        window.alphaValue = 0.01;
        window.contentView = view;
        [window orderBack:nil];
        [view loadRequest:[NSURLRequest requestWithURL:[NSURL URLWithString:@"tauri://localhost/"]]];
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 30 * NSEC_PER_SEC), dispatch_get_main_queue(), ^{ NSLog(@"WebKit smoke timed out"); exit(1); });
        [NSApp run];
    }
    return 1;
}
