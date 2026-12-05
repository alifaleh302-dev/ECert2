import 'package:material_ui/material_ui.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'app_error_views.dart';

/// Standard loading / empty / error / data rendering for AsyncValue screens.
class AsyncStateView<T> extends StatelessWidget {
  const AsyncStateView({
    super.key,
    required this.value,
    required this.builder,
    this.onRetry,
    this.isEmpty,
    this.emptyBuilder,
    this.loadingBuilder,
  });

  final AsyncValue<T> value;
  final Widget Function(T data) builder;
  final Future<void> Function()? onRetry;
  final bool Function(T data)? isEmpty;
  final WidgetBuilder? emptyBuilder;
  final WidgetBuilder? loadingBuilder;

  @override
  Widget build(BuildContext context) {
    return value.when(
      skipLoadingOnRefresh: true,
      data: (data) {
        if (isEmpty?.call(data) == true) {
          return emptyBuilder?.call(context) ??
              const EmptyView(title: 'لا توجد بيانات لعرضها');
        }
        return builder(data);
      },
      loading: () => loadingBuilder?.call(context) ?? const LoadingView(),
      error: (error, _) => ErrorStateView(error: error, onRetry: onRetry),
    );
  }
}
