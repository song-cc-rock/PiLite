#import <AppKit/AppKit.h>
#import <objc/runtime.h>

// Scale the native controls around their centers without moving the title bar.
void pilite_size_window_buttons(void *handle) {
    NSWindow *window = (__bridge NSWindow *)handle;
    for (NSNumber *kind in @[@(NSWindowCloseButton), @(NSWindowMiniaturizeButton), @(NSWindowZoomButton)]) {
        NSButton *button = [window standardWindowButton:kind.unsignedIntegerValue];
        if (!button) continue;
        NSRect bounds = button.bounds;
        NSRect frame = button.frame;
        button.frame = NSInsetRect(frame, -frame.size.width / 12, -frame.size.height / 12);
        button.bounds = bounds;
    }
}

// All access is on AppKit's main thread. Keep Tauri's existing delegate intact.
static NSDictionary *snapshot;
static void (*dispatchAction)(const char *);

@interface PiLiteDockActions : NSObject
+ (void)selectChat:(NSMenuItem *)item;
@end

@implementation PiLiteDockActions
+ (void)selectChat:(NSMenuItem *)item {
    NSString *identifier = item.representedObject;
    if (identifier.length) dispatchAction(identifier.UTF8String);
}
@end

static void addAction(NSMenu *menu, NSString *title, NSString *identifier) {
    NSMenuItem *item = [menu addItemWithTitle:title action:@selector(selectChat:) keyEquivalent:@""];
    item.target = PiLiteDockActions.class;
    item.representedObject = identifier;
}

static NSMenu *dockMenu(__unused id delegate, __unused SEL selector, __unused NSApplication *app) {
    NSMenu *menu = [[NSMenu alloc] initWithTitle:@""];
    NSArray *rows = snapshot[@"rows"];
    if (rows.count) {
        NSMenuItem *heading = [menu addItemWithTitle:snapshot[@"recent"] action:NULL keyEquivalent:@""];
        heading.enabled = NO;
        NSMenu *target = menu;
        for (NSUInteger i = 0; i < rows.count; i++) {
            if (i == 3) {
                NSMenuItem *more = [menu addItemWithTitle:snapshot[@"more"] action:NULL keyEquivalent:@""];
                target = [[NSMenu alloc] initWithTitle:more.title];
                more.submenu = target;
            }
            addAction(target, rows[i][@"title"], rows[i][@"id"]);
        }
        [menu addItem:NSMenuItem.separatorItem];
    }
    addAction(menu, snapshot[@"new"], @"new");
    return menu;
}

void pilite_dock_update(const void *bytes, size_t length, void (*action)(const char *)) {
    NSData *data = [NSData dataWithBytes:bytes length:length];
    snapshot = [NSJSONSerialization JSONObjectWithData:data options:0 error:nil];
    dispatchAction = action;
    static dispatch_once_t once;
    dispatch_once(&once, ^{
        // AppKit caches optional delegate callbacks when the delegate is assigned.
        id<NSApplicationDelegate> delegate = NSApp.delegate;
        SEL selector = @selector(applicationDockMenu:);
        if (![delegate respondsToSelector:selector] &&
            class_addMethod(object_getClass(delegate), selector, (IMP)dockMenu, "@@:@")) {
            NSApp.delegate = nil;
            NSApp.delegate = delegate;
        }
    });
}
