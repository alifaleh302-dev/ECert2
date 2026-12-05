import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../core/push/push_notification_service.dart';

class AppShell extends ConsumerStatefulWidget {
  const AppShell({super.key, required this.navigationShell});

  final StatefulNavigationShell navigationShell;

  @override
  ConsumerState<AppShell> createState() => _AppShellState();
}

class _AppShellState extends ConsumerState<AppShell> {
  StreamSubscription<PushMessage>? _messageSubscription;
  StreamSubscription<String>? _openedSubscription;

  @override
  void initState() {
    super.initState();
    final push = ref.read(pushNotificationServiceProvider);
    _messageSubscription = push.foregroundMessages.listen(_showForeground);
    _openedSubscription = push.openedUrls.listen(_openUrl);

    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (!mounted) return;
      final initial = push.takeInitialUrl();
      if (initial != null) _openUrl(initial);
    });
  }

  @override
  void dispose() {
    _messageSubscription?.cancel();
    _openedSubscription?.cancel();
    super.dispose();
  }

  void _showForeground(PushMessage message) {
    if (!mounted) return;
    final messenger = ScaffoldMessenger.of(context);
    messenger.showSnackBar(
      SnackBar(
        content: Text(
          message.body.isEmpty
              ? message.title
              : '${message.title}\n${message.body}',
          maxLines: 4,
          overflow: TextOverflow.ellipsis,
        ),
        action: message.url == null
            ? null
            : SnackBarAction(
                label: 'فتح',
                onPressed: () => _openUrl(message.url!),
              ),
      ),
    );
  }

  void _openUrl(String url) {
    if (!mounted) return;
    if (!url.startsWith('/') || url.startsWith('//')) return;
    context.go(url);
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      body: widget.navigationShell,
      bottomNavigationBar: NavigationBar(
        selectedIndex: widget.navigationShell.currentIndex,
        onDestinationSelected: (index) => widget.navigationShell.goBranch(
          index,
          initialLocation: index == widget.navigationShell.currentIndex,
        ),
        destinations: const [
          NavigationDestination(
            icon: Icon(Icons.home_outlined),
            selectedIcon: Icon(Icons.home_rounded),
            label: 'الرئيسية',
          ),
          NavigationDestination(
            icon: Icon(Icons.menu_book_outlined),
            selectedIcon: Icon(Icons.menu_book_rounded),
            label: 'الدورات',
          ),
          NavigationDestination(
            icon: Icon(Icons.dashboard_outlined),
            selectedIcon: Icon(Icons.dashboard_rounded),
            label: 'البوابة',
          ),
          NavigationDestination(
            icon: Icon(Icons.more_horiz_rounded),
            selectedIcon: Icon(Icons.more_horiz_rounded),
            label: 'المزيد',
          ),
        ],
      ),
    );
  }
}
