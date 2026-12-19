import 'dart:async';
import 'dart:convert';
import 'package:flutter/material.dart';
import 'package:http/http.dart' as http;
import 'package:supabase_flutter/supabase_flutter.dart';
import 'package:url_launcher/url_launcher.dart';

import '../../constants/colors.dart';
import '../../constants/config.dart';

class _AggregatorSpec {
  final String id;
  final String label;
  final String subtitle;
  final bool isCard;
  final Color brandColor;
  final String badgeText;

  /// Logo officiel de l'agrégateur (PNG carré, fond transparent ou blanc).
  /// Tant que le fichier n'est pas fourni, la pastille de couleur s'affiche.
  final String logoAsset;

  const _AggregatorSpec({
    required this.id,
    required this.label,
    required this.subtitle,
    required this.isCard,
    required this.brandColor,
    required this.badgeText,
    required this.logoAsset,
  });
}

/// Logo officiel de l'agrégateur ; pastille de couleur si le fichier manque.
class _AggregatorLogo extends StatelessWidget {
  final _AggregatorSpec spec;
  const _AggregatorLogo({required this.spec});

  Widget _badge() => Container(
        width: 34,
        height: 34,
        decoration: BoxDecoration(
          color: spec.brandColor,
          borderRadius: BorderRadius.circular(8),
        ),
        alignment: Alignment.center,
        child: spec.isCard
            ? const Icon(Icons.credit_card_rounded, color: Colors.white, size: 19)
            : Text(
                spec.badgeText,
                style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w900, fontSize: 13),
              ),
      );

  @override
  Widget build(BuildContext context) {
    return ClipRRect(
      borderRadius: BorderRadius.circular(8),
      child: Container(
        width: 34,
        height: 34,
        color: Colors.white,
        child: Image.asset(
          spec.logoAsset,
          width: 34,
          height: 34,
          fit: BoxFit.contain,
          semanticLabel: spec.label,
          errorBuilder: (_, __, ___) => _badge(),
        ),
      ),
    );
  }
}

class DonationModal extends StatefulWidget {
  const DonationModal({super.key});

  static Future<void> show(BuildContext context) {
    return showModalBottomSheet(
      context: context,
      isScrollControlled: true,
      backgroundColor: Colors.transparent,
      builder: (context) => const DonationModal(),
    );
  }

  @override
  State<DonationModal> createState() => _DonationModalState();
}

class _DonationModalState extends State<DonationModal> {
  static const Map<String, Map<String, dynamic>> _currencies = {
    'USD': {
      'symbol': r'$',
      'label': r'$ USD',
      'amounts': [5.0, 10.0, 20.0, 50.0, 100.0],
    },
    'GBP': {
      'symbol': '£',
      'label': '£ GBP',
      'amounts': [5.0, 10.0, 20.0, 50.0, 100.0],
    },
    'FCFA': {
      'symbol': 'FCFA',
      'label': 'FCFA',
      'amounts': [2000.0, 5000.0, 10000.0, 25000.0, 50000.0],
    },
    'FC': {
      'symbol': 'FC',
      'label': 'FC (CDF)',
      'amounts': [5000.0, 10000.0, 25000.0, 50000.0, 100000.0],
    },
  };

  static const List<_AggregatorSpec> _aggregators = [
    _AggregatorSpec(
      id: 'M-Pesa',
      label: 'M-Pesa',
      subtitle: 'Push USSD Vodacom',
      isCard: false,
      brandColor: Color(0xFFE60000),
      badgeText: 'M',
      logoAsset: 'assets/images/payments/mpesa.png',
    ),
    _AggregatorSpec(
      id: 'Airtel Money',
      label: 'Airtel Money',
      subtitle: 'Push USSD Airtel',
      isCard: false,
      brandColor: Color(0xFFDC2626),
      badgeText: 'A',
      logoAsset: 'assets/images/payments/airtel_money.png',
    ),
    _AggregatorSpec(
      id: 'Orange Money',
      label: 'Orange Money',
      subtitle: 'Push USSD Orange',
      isCard: false,
      brandColor: Color(0xFFFF7900),
      badgeText: 'O',
      logoAsset: 'assets/images/payments/orange_money.png',
    ),
    _AggregatorSpec(
      id: 'Afrimoney',
      label: 'Afrimoney',
      subtitle: 'Push USSD Africell',
      isCard: false,
      brandColor: Color(0xFF7C3AED),
      badgeText: 'Af',
      logoAsset: 'assets/images/payments/afrimoney.png',
    ),
    _AggregatorSpec(
      id: 'Visa / Mastercard',
      label: 'Carte Bancaire',
      subtitle: 'Page sécurisée Visa / MC',
      isCard: true,
      brandColor: Color(0xFF1D4ED8),
      badgeText: 'CB',
      logoAsset: 'assets/images/payments/visa_mastercard.png',
    ),
  ];

  String _selectedCurrency = 'USD';
  double _selectedAmount = 10.0;
  _AggregatorSpec _selectedAggregator = _aggregators.first;

  final TextEditingController _customAmountController = TextEditingController();
  final TextEditingController _phoneController = TextEditingController();
  final TextEditingController _donorNameController = TextEditingController();
  final TextEditingController _donorEmailController = TextEditingController();

  bool _isProcessing = false;
  bool _ussdWaiting = false;
  String? _donationReference;
  String? _donationStatus;
  String? _errorMessage;
  Timer? _pollTimer;

  @override
  void initState() {
    super.initState();
    final user = Supabase.instance.client.auth.currentUser;
    if (user != null) {
      _donorEmailController.text = user.email ?? '';
      _donorNameController.text = user.userMetadata?['display_name']?.toString() ?? '';
    }
  }

  @override
  void dispose() {
    _pollTimer?.cancel();
    _customAmountController.dispose();
    _phoneController.dispose();
    _donorNameController.dispose();
    _donorEmailController.dispose();
    super.dispose();
  }

  String get _currencySymbol => _currencies[_selectedCurrency]!['symbol'] as String;
  List<double> get _predefinedAmounts => _currencies[_selectedCurrency]!['amounts'] as List<double>;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: EdgeInsets.only(
        top: 16,
        left: 20,
        right: 20,
        bottom: MediaQuery.of(context).viewInsets.bottom + 24,
      ),
      decoration: const BoxDecoration(
        color: EeccColors.surface,
        borderRadius: BorderRadius.vertical(top: Radius.circular(24)),
      ),
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Center(
              child: Container(
                width: 40,
                height: 4,
                margin: const EdgeInsets.only(bottom: 16),
                decoration: BoxDecoration(
                  color: EeccColors.border,
                  borderRadius: BorderRadius.circular(2),
                ),
              ),
            ),
            Row(
              children: [
                Container(
                  padding: const EdgeInsets.all(10),
                  decoration: BoxDecoration(
                    color: EeccColors.goldLiturgical.withOpacity(0.12),
                    borderRadius: BorderRadius.circular(12),
                  ),
                  child: const Icon(Icons.volunteer_activism_rounded, color: EeccColors.goldLiturgical),
                ),
                const SizedBox(width: 12),
                const Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      'Soutenir l\'œuvre',
                      style: TextStyle(fontSize: 22, fontWeight: FontWeight.bold, color: EeccColors.textMain),
                    ),
                    Text(
                      'Paiement sécurisé par Mobile Money ou carte',
                      style: TextStyle(fontSize: 13, color: EeccColors.textSecondary),
                    ),
                  ],
                ),
              ],
            ),
            const SizedBox(height: 18),

            if (_ussdWaiting) ...[
              _buildUssdConfirmationCard(),
            ] else ...[
              // 1. Choix de la Devise ($, £, FCFA, FC)
              const Text('Devise', style: TextStyle(fontWeight: FontWeight.w600, color: EeccColors.textMain)),
              const SizedBox(height: 8),
              Row(
                children: _currencies.entries.map((entry) {
                  final active = _selectedCurrency == entry.key;
                  return Expanded(
                    child: Padding(
                      padding: const EdgeInsets.only(right: 6),
                      child: ChoiceChip(
                        label: Center(child: Text(entry.value['label'] as String, style: const TextStyle(fontSize: 12))),
                        selected: active,
                        selectedColor: EeccColors.primary,
                        labelStyle: TextStyle(
                          color: active ? Colors.white : EeccColors.textMain,
                          fontWeight: FontWeight.bold,
                        ),
                        onSelected: (sel) {
                          if (!sel) return;
                          setState(() {
                            _selectedCurrency = entry.key;
                            _selectedAmount = (_currencies[entry.key]!['amounts'] as List<double>)[1];
                            _customAmountController.clear();
                          });
                        },
                      ),
                    ),
                  );
                }).toList(),
              ),
              const SizedBox(height: 14),

              // 2. Montants prédéfinis
              Text('Montant ($_selectedCurrency)', style: const TextStyle(fontWeight: FontWeight.w600, color: EeccColors.textMain)),
              const SizedBox(height: 8),
              Wrap(
                spacing: 8,
                runSpacing: 6,
                children: _predefinedAmounts.map((amount) {
                  final isSelected = _selectedAmount == amount;
                  return ChoiceChip(
                    label: Text('${amount.toInt()} $_currencySymbol'),
                    selected: isSelected,
                    selectedColor: EeccColors.primary,
                    labelStyle: TextStyle(
                      color: isSelected ? Colors.white : EeccColors.textMain,
                      fontWeight: FontWeight.bold,
                    ),
                    onSelected: (selected) {
                      if (selected) {
                        setState(() {
                          _selectedAmount = amount;
                          _customAmountController.clear();
                        });
                      }
                    },
                  );
                }).toList(),
              ),
              const SizedBox(height: 12),

              TextField(
                controller: _customAmountController,
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                decoration: InputDecoration(
                  labelText: 'Ou montant personnalisé ($_currencySymbol)',
                  prefixIcon: const Icon(Icons.payments_outlined),
                  border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                ),
                onChanged: (val) {
                  final parsed = double.tryParse(val.replaceAll(',', '.'));
                  if (parsed != null && parsed > 0) {
                    setState(() => _selectedAmount = parsed);
                  }
                },
              ),
              const SizedBox(height: 16),

              // 3. Agrégateurs avec logos
              const Text('Payer avec', style: TextStyle(fontWeight: FontWeight.w600, color: EeccColors.textMain)),
              const SizedBox(height: 8),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: _aggregators.map((agg) {
                  final selected = _selectedAggregator.id == agg.id;
                  return InkWell(
                    borderRadius: BorderRadius.circular(12),
                    onTap: () => setState(() => _selectedAggregator = agg),
                    child: Container(
                      width: (MediaQuery.of(context).size.width - 56) / 2,
                      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 10),
                      decoration: BoxDecoration(
                        color: selected ? agg.brandColor.withOpacity(0.1) : EeccColors.background,
                        borderRadius: BorderRadius.circular(12),
                        border: Border.all(
                          color: selected ? agg.brandColor : EeccColors.border,
                          width: selected ? 2 : 1,
                        ),
                      ),
                      child: Row(
                        children: [
                          _AggregatorLogo(spec: agg),
                          const SizedBox(width: 8),
                          Expanded(
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(agg.label, style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 13), overflow: TextOverflow.ellipsis),
                                Text(agg.subtitle, style: const TextStyle(fontSize: 12, color: EeccColors.textSecondary), overflow: TextOverflow.ellipsis),
                              ],
                            ),
                          ),
                        ],
                      ),
                    ),
                  );
                }).toList(),
              ),
              const SizedBox(height: 14),

              if (!_selectedAggregator.isCard) ...[
                TextField(
                  controller: _phoneController,
                  keyboardType: TextInputType.phone,
                  decoration: InputDecoration(
                    labelText: 'Numéro ${_selectedAggregator.label} (+243...)',
                    prefixIcon: const Icon(Icons.phone_iphone_rounded),
                    border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                  ),
                ),
                const SizedBox(height: 12),
              ],

              TextField(
                controller: _donorNameController,
                decoration: InputDecoration(
                  labelText: 'Nom complet (pour le reçu)',
                  border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                ),
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _donorEmailController,
                decoration: InputDecoration(
                  labelText: 'E-mail (optionnel)',
                  border: OutlineInputBorder(borderRadius: BorderRadius.circular(12)),
                ),
              ),

              if (_errorMessage != null) ...[
                const SizedBox(height: 12),
                Container(
                  padding: const EdgeInsets.all(10),
                  decoration: BoxDecoration(
                    color: EeccColors.danger.withOpacity(0.1),
                    borderRadius: BorderRadius.circular(8),
                  ),
                  child: Text(_errorMessage!, style: const TextStyle(color: EeccColors.danger, fontSize: 12, fontWeight: FontWeight.w600)),
                ),
              ],

              const SizedBox(height: 18),
              _isProcessing
                  ? const Center(child: Padding(padding: EdgeInsets.all(12), child: CircularProgressIndicator(color: EeccColors.primary)))
                  : SizedBox(
                      width: double.infinity,
                      height: 50,
                      child: ElevatedButton(
                        style: ElevatedButton.styleFrom(
                          backgroundColor: EeccColors.primary,
                          shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
                        ),
                        onPressed: _processDonation,
                        child: Text(
                          _selectedAggregator.isCard
                              ? 'Donner ${_selectedAmount.toStringAsFixed(0)} $_currencySymbol par carte'
                              : 'Donner ${_selectedAmount.toStringAsFixed(0)} $_currencySymbol par Mobile Money',
                          style: const TextStyle(fontSize: 15, fontWeight: FontWeight.bold, color: Colors.white),
                        ),
                      ),
                    ),
            ],
          ],
        ),
      ),
    );
  }

  Widget _buildUssdConfirmationCard() {
    final confirmed = _donationStatus == 'confirmed';
    final failed = _donationStatus == 'failed';

    return Container(
      padding: const EdgeInsets.all(18),
      decoration: BoxDecoration(
        color: EeccColors.background,
        borderRadius: BorderRadius.circular(16),
        border: Border.all(color: EeccColors.border),
      ),
      child: Column(
        children: [
          Icon(
            confirmed ? Icons.check_circle_rounded : (failed ? Icons.error_outline : Icons.phonelink_ring_rounded),
            size: 52,
            color: confirmed ? Colors.green : (failed ? EeccColors.danger : EeccColors.primary),
          ),
          const SizedBox(height: 12),
          Text(
            confirmed
                ? 'Don confirmé avec succès !'
                : (failed ? 'Paiement annulé ou refusé' : 'Notification Push USSD envoyée'),
            style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 16),
          ),
          const SizedBox(height: 8),
          Text(
            confirmed
                ? 'Merci pour votre générosité. Référence : $_donationReference'
                : 'Validez la demande Maishapay (${_selectedAggregator.label}) sur votre téléphone (${_phoneController.text}) avec votre code secret Mobile Money.',
            textAlign: TextAlign.center,
            style: const TextStyle(fontSize: 13, color: EeccColors.textSecondary, height: 1.4),
          ),
          const SizedBox(height: 16),
          if (!confirmed && !failed) const LinearProgressIndicator(color: EeccColors.primary),
          const SizedBox(height: 14),
          Row(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              TextButton(
                onPressed: () {
                  _pollTimer?.cancel();
                  setState(() => _ussdWaiting = false);
                },
                child: const Text('Modifier'),
              ),
              const SizedBox(width: 12),
              ElevatedButton(
                onPressed: () => Navigator.of(context).pop(),
                child: Text(confirmed ? 'Terminer' : 'Fermer'),
              ),
            ],
          ),
        ],
      ),
    );
  }

  Future<void> _processDonation() async {
    setState(() {
      _isProcessing = true;
      _errorMessage = null;
    });

    final amount = double.tryParse(_selectedAmount.toStringAsFixed(2)) ?? 0.0;
    final phone = _phoneController.text.trim();
    final donorName = _donorNameController.text.trim();
    final donorEmail = _donorEmailController.text.trim();

    if (amount <= 0) {
      setState(() {
        _isProcessing = false;
        _errorMessage = 'Veuillez entrer un montant valide.';
      });
      return;
    }

    if (!_selectedAggregator.isCard && phone.length < 6) {
      setState(() {
        _isProcessing = false;
        _errorMessage = 'Veuillez saisir votre numéro ${_selectedAggregator.label}.';
      });
      return;
    }

    try {
      final session = Supabase.instance.client.auth.currentSession;
      final token = session?.accessToken ?? EeccConfig.supabaseAnonKey;

      final uri = Uri.parse('${EeccConfig.supabaseUrl}/functions/v1/create-donation-intent');
      final response = await http.post(
        uri,
        headers: {
          'Content-Type': 'application/json',
          'apikey': EeccConfig.supabaseAnonKey,
          'Authorization': 'Bearer $token',
        },
        body: jsonEncode({
          'amount': amount,
          'currency': _selectedCurrency,
          'donor_name': donorName.isNotEmpty ? donorName : null,
          'donor_email': donorEmail.isNotEmpty ? donorEmail : null,
          'donor_phone': phone.isNotEmpty ? phone : null,
          'method': _selectedAggregator.isCard ? 'card' : 'mobile_money',
          'payment_channel': _selectedAggregator.id,
        }),
      );

      final data = jsonDecode(response.body) as Map<String, dynamic>;
      if (response.statusCode != 200 || data['success'] != true) {
        throw Exception(data['error'] ?? 'Erreur Maishapay');
      }

      final donation = data['donation'] as Map<String, dynamic>;
      _donationReference = donation['reference']?.toString();
      _donationStatus = donation['status']?.toString() ?? 'pending';
      final checkoutUrl = data['checkout_url'] as String?;
      final ussdPushSent = data['ussd_push_sent'] == true;

      if (!_selectedAggregator.isCard && (ussdPushSent || checkoutUrl == null)) {
        setState(() {
          _isProcessing = false;
          _ussdWaiting = true;
        });
        _startStatusPolling();
        return;
      }

      if (checkoutUrl != null && checkoutUrl.isNotEmpty) {
        final paymentUri = Uri.parse(checkoutUrl);
        if (await launchUrl(paymentUri, mode: LaunchMode.externalApplication)) {
          if (mounted) Navigator.of(context).pop();
          return;
        }
      }

      setState(() {
        _isProcessing = false;
        _ussdWaiting = true;
      });
      _startStatusPolling();
    } catch (e) {
      if (mounted) {
        setState(() {
          _isProcessing = false;
          _errorMessage = 'Impossible d\'initier le don. Vérifiez votre connexion Internet.';
        });
      }
    }
  }

  void _startStatusPolling() {
    _pollTimer?.cancel();
    if (_donationReference == null) return;
    _pollTimer = Timer.periodic(const Duration(seconds: 4), (_) async {
      try {
        final row = await Supabase.instance.client
            .from('donations')
            .select('status')
            .eq('reference', _donationReference!)
            .maybeSingle();
        final st = row?['status']?.toString();
        if (st != null && st != _donationStatus && mounted) {
          setState(() => _donationStatus = st);
          if (st == 'confirmed' || st == 'failed') {
            _pollTimer?.cancel();
          }
        }
      } catch (_) {}
    });
  }
}
